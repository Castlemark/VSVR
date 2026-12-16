namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private bool stereoProviderAttempted;
    private bool awaitingInitialMotion;
    private string? stereoProviderDecline;
    private int providerPairs, providerWarmupFailures;

    // FSR4 retirement drains both queues. Only change plans between frames.
    private void ApplyStereoTargets()
    {
        if (Device.OpenXr is not { } xr) return;
        if (RequestedStereoProvider is not { } provider)
        {
            ApplySimulatedTargets(xr);
            return;
        }

        bool ready = diagnosticWorldReady && platform.DoPostProcessingEffects &&
            GameFramebufferBindings.OffscreenEnabled(platform);
        if (Graphics.StereoUpscaler is { } active)
        {
            if (active.Failure == null && ready &&
                xr.EyeExtent(0) == (active.Plan(0).DisplayWidth, active.Plan(0).DisplayHeight) &&
                xr.EyeExtent(1) == (active.Plan(1).DisplayWidth, active.Plan(1).DisplayHeight)) return;
            platform.Logger.Warning("VulkanStory: ending stereo {0}: {1}; restoring native targets.",
                active.Provider, active.Failure ?? "world or target configuration changed");
            Graphics.StereoUpscaler = null;
            stereoProviderDecline = active.Failure ?? "world or target configuration changed";
            active.Dispose();
        }
        else
        {
            if (stereoProviderAttempted || !ready) return;
            stereoProviderAttempted = true;
            string? error;
            try
            {
                Graphics.StereoUpscaler = StereoUpscalerPair.TryOpen(Device, upscalers!, provider,
                    xr.EyeExtent(0), xr.EyeExtent(1), RequestedStereoQuality, services.RendererSettings.LodBiasOffset,
                    message => platform.Logger.Notification("{0}", message), out error);
            }
            catch (Exception failure) { error = failure.Message; }
            if (Graphics.StereoUpscaler == null)
            {
                stereoProviderDecline = error ?? "initialization declined";
                platform.Logger.Warning("VulkanStory: stereo {0} declined: {1}; keeping native targets.", provider, error);
                return;
            }
        }
        platform.RebuildFrameBuffers();
    }

    private void DispatchStereoUpscaler(StereoUpscalerPair provider)
    {
        if (provider.Failure != null || Graphics.UpscaledThisFrame) return;
        int eye = OpenXrEye;
        var temporal = Temporal.Snapshot();
        if (!temporal.MotionValid || !temporal.HasCamera || temporal.FrameId != Device.LatencyFrameId)
        {
            awaitingInitialMotion = temporal.FrameId == Device.LatencyFrameId && !temporal.MotionValid;
            failureReason = Temporal.MotionReadiness;
            return;
        }
        if (stereoHistoryReusable && temporal.Provider.Reset)
        {
            failureReason = "late history reset";
            return;
        }
        try
        {
            var plan = provider.Plan(eye);
            var buffers = platform.FrameBuffers;
            var targets = Graphics.ReconstructionTargets(eye);
            var output = targets.Output;
            int motion = Graphics.FrameState.MotionAttachment;
            if (buffers.Count <= GameGraphicsAdapter.UpscaledSceneIndex ||
                buffers[0] is not { } primary || motion < 0 || motion >= primary.ColorTextureIds.Length ||
                buffers[GameGraphicsAdapter.UpscaledSceneIndex] is not { } composite ||
                (primary.Width, primary.Height) != (plan.RenderWidth, plan.RenderHeight) ||
                (output.Width, output.Height) != (plan.DisplayWidth, plan.DisplayHeight) ||
                (composite.Width, composite.Height) != (plan.DisplayWidth, plan.DisplayHeight) ||
                output.ColorTextureIds[0] == composite.ColorTextureIds[0])
            {
                provider.Failure = "eye targets do not match SDK plan";
                return;
            }
            if (!Graphics.PrepareSdkMotion(temporal, buffers, targets.Motion))
            {
                failureReason = Graphics.SdkMotionReadiness;
                return;
            }
            bool oit = Graphics.UsesFsr3Inputs && Graphics.Fsr3HasComposition;
            var view = Device.OpenXr!.Eye(eye);
            var constants = temporal.Provider with
            {
                Reset = !stereoHistoryReusable,
                FovRadians = view.AngleUp - view.AngleDown
            };
            var input = targets.Input ?? primary;
            if (targets.Input != null) Device.ExtractStereoEye(primary.FboId, input.FboId, eye);
            var frame = new UpscalerFrame(input.ColorTextureIds[0], input.DepthTextureId,
                Graphics.PreparedSdkMotionTexture, output.ColorTextureIds[0], constants,
                oit ? buffers[1].ColorTextureIds[1] : 0, oit, primary.ColorTextureIds[motion]);
            if (!provider.Evaluate(eye, frame, out string? error))
            {
                provider.Failure = error ?? "SDK dispatch refused";
                return;
            }
            if (ProbeRejectsProviderDispatch(eye))
            {
                provider.Failure = "injected failure after right-eye SDK dispatch";
                return;
            }
            if (!Device.UpscaleDepthNearest(input.DepthTextureId, composite.DepthTextureId))
            {
                provider.Failure = "late overlay depth blit unsupported";
                return;
            }
            Graphics.PublishReconstructedEye(targets);
            if (StereoTemporalProbeActive || providerPairs < 8 || constants.Reset)
                providerEyes[eye] = new
                {
                    eye, provider.Provider, provider.Quality, temporal.FrameId, stereoPhase,
                    plan.RenderWidth, plan.RenderHeight, plan.DisplayWidth, plan.DisplayHeight,
                    constants.Reset, constants.JitterX, constants.JitterY, constants.FovRadians,
                    frame.Color, frame.Depth, frame.MaterialMotionSource, frame.Motion, frame.Output,
                    frame.Composition, composite = composite.ColorTextureIds[0],
                    dlssFeature = provider.DlssFeature(eye),
                    exchange = provider.Provider == "fsr4" ? Device.StereoFsr4Exchange : null
                };
        }
        catch (Exception failure) { provider.Failure = failure.Message; }
    }
}
