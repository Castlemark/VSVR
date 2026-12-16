namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    internal readonly record struct StereoRequest(string Provider, string Quality, float Bias, string Preset,
        (int Width, int Height) Left, (int Width, int Height) Right)
    {
        internal static StereoRequest? Select(RendererSettings settings, (int Width, int Height) left,
            (int Width, int Height) right, string? trial, string trialQuality, string? fault)
        {
            if (fault is not (null or "vendor-right-failure")) return null;
            string provider = trial ?? settings.Upscaler;
            return provider == "off" ? null : new(provider, trial == null ? settings.UpscalerQuality : trialQuality,
                settings.UpscalerLodBiasOffset, provider == "dlss" ? settings.DlssPreset : "default", left, right);
        }
    }
    private StereoRequest? stereoAttempt;
    private bool awaitingInitialMotion;
    private string? stereoProviderDecline;
    private int providerPairs, providerWarmupFailures;

    // FSR4 retirement drains both queues. Only change plans between frames.
    private void ApplyStereoTargets()
    {
        if (Device.OpenXr is not { } xr) return;
        var settings = services.RendererSettings.Settings;
        bool ready = diagnosticWorldReady && platform.DoPostProcessingEffects &&
            GameFramebufferBindings.OffscreenEnabled(platform);
        StereoRequest? request = ready ? StereoRequest.Select(settings, xr.EyeExtent(0), xr.EyeExtent(1),
            RequestedStereoProvider, RequestedStereoQuality, stereoTemporalFault) : null;
        var active = Graphics.StereoUpscaler;
        if (request == stereoAttempt && active?.Failure == null)
        {
            if (request == null) ApplySimulatedTargets(xr);
            return;
        }
        // Latch a failed plan until a real change, rather than reinitializing on every frame.
        stereoProviderDecline = active?.Failure;
        if (active != null)
        {
            Graphics.StereoUpscaler = null;
            active.Dispose();
            if (stereoProviderDecline != null)
                platform.Logger.Warning("VulkanStory: ending stereo {0}: {1}; restoring native targets.",
                    active.Provider, stereoProviderDecline);
        }
        if (request != stereoAttempt)
        {
            stereoAttempt = request;
            stereoProviderDecline = null;
            providerPairs = providerWarmupFailures = 0;
            if (request is { } next) OpenStereoTargets(next);
        }
        if (active != null || Graphics.StereoUpscaler != null)
        {
            if (rebuildTargetsPending && TerrainShadersReady()) return;
            platform.RebuildFrameBuffers();
        }
    }

    private void OpenStereoTargets(StereoRequest next)
    {
        try
        {
            Graphics.StereoUpscaler = StereoUpscalerPair.TryOpen(Device, upscalers!, next.Provider,
                next.Left, next.Right, next.Quality, next.Bias,
                message => platform.Logger.Notification("{0}", message), out stereoProviderDecline);
        }
        catch (Exception failure) { stereoProviderDecline = failure.Message; }
        if (Graphics.StereoUpscaler == null)
            platform.Logger.Warning("VulkanStory: stereo {0} declined: {1}; keeping native targets.",
                next.Provider, stereoProviderDecline ??= "initialization declined");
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
