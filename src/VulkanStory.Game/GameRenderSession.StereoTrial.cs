namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    // Not a renderer setting. Never select a provider based on saved desktop preferences.
    private static readonly string? requestedTrial = Environment.GetEnvironmentVariable("VULKANSTORY_STEREO_SR_TRIAL");
    private static string? TrialProvider => (stereoTemporalFault == null ||
        (HeadlessHarnessOptions.Stereo && stereoTemporalFault == "vendor-right-failure")) &&
        requestedTrial is "dlss" or "xess" or "fsr3" or "fsr4" ? requestedTrial : null;
    private bool trialAttempted;
    private int trialPairs, trialWarmupFailures;
    private readonly object?[] trialEyes = new object?[2];
    private bool StereoTemporalActive => stereoPairTaa || Graphics.StereoTrial != null;

    // Between frames only: FSR4 retirement drains both queues. Never retire from the post tail.
    private void ApplyStereoTrialTargets()
    {
        if (TrialProvider is not { } provider || Device.OpenXr is not { } xr) return;
        if (Graphics.StereoTrial is { } active)
        {
            if (active.Failure == null && diagnosticWorldReady &&
                GameFramebufferBindings.OffscreenEnabled(platform) && platform.DoPostProcessingEffects &&
                xr.EyeExtent(0) == (active.Plan(0).DisplayWidth, active.Plan(0).DisplayHeight) &&
                xr.EyeExtent(1) == (active.Plan(1).DisplayWidth, active.Plan(1).DisplayHeight)) return;
            platform.Logger.Warning("VulkanStory: ending stereo {0} trial: {1}; restoring native targets.",
                active.Provider, active.Failure ?? "world or target configuration changed");
            active.Dispose();
            Graphics.StereoTrial = null;
            platform.RebuildFrameBuffers();
            return;
        }
        if (trialAttempted || !diagnosticWorldReady || !platform.DoPostProcessingEffects ||
            !GameFramebufferBindings.OffscreenEnabled(platform)) return;
        trialAttempted = true;
        string quality = Environment.GetEnvironmentVariable("VULKANSTORY_STEREO_SR_QUALITY") ?? "quality";
        string? error;
        try
        {
            Graphics.StereoTrial = StereoProviderTrial.TryOpen(Device, upscalers!, provider,
                xr.EyeExtent(0), xr.EyeExtent(1), quality, services.RendererSettings.LodBiasOffset,
                message => platform.Logger.Notification("{0}", message), out error);
        }
        catch (Exception failure) { error = failure.Message; }
        if (Graphics.StereoTrial == null)
        {
            platform.Logger.Warning("VulkanStory: stereo {0} trial declined: {1}; keeping native targets.", TrialProvider, error);
            return;
        }
        platform.RebuildFrameBuffers();
    }

    private void RenderStereoTrial(StereoProviderTrial trial)
    {
        int eye = OpenXrEye;
        if (trial.Failure != null || Graphics.UpscaledThisFrame) return;
        var plan = trial.Plan(eye);
        var buffers = platform.FrameBuffers;
        int motion = Graphics.FrameState.MotionAttachment;
        var temporal = Temporal.Snapshot();
        if (!temporal.MotionValid || !temporal.HasCamera || temporal.FrameId != Device.LatencyFrameId)
        {
            failureReason = Temporal.MotionReadiness;
            return;
        }
        if (stereoHistoryReusable && temporal.Provider.Reset)
        {
            failureReason = "late history reset";
            return;
        }
        if (buffers.Count <= GameGraphicsAdapter.StereoSdkOutputIndex ||
            buffers[0] is not { } primary || motion < 0 || motion >= primary.ColorTextureIds.Length ||
            buffers[GameGraphicsAdapter.StereoSdkOutputIndex] is not { } output ||
            buffers[GameGraphicsAdapter.UpscaledSceneIndex] is not { } composite ||
            (primary.Width, primary.Height) != (plan.RenderWidth, plan.RenderHeight) ||
            (output.Width, output.Height) != (plan.DisplayWidth, plan.DisplayHeight) ||
            (composite.Width, composite.Height) != (plan.DisplayWidth, plan.DisplayHeight) ||
            output.ColorTextureIds[0] == composite.ColorTextureIds[0])
        {
            trial.Failure = "eye targets do not match SDK plan";
            return;
        }
        try
        {
            if (!Graphics.PrepareSdkMotion(temporal, buffers))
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
            var input = primary;
            if (buffers.Count > GameGraphicsAdapter.StereoSdkInputIndex)
            {
                input = buffers[GameGraphicsAdapter.StereoSdkInputIndex];
                Device.ExtractStereoEye(primary.FboId, input.FboId, eye);
            }
            var frame = new UpscalerFrame(input.ColorTextureIds[0], input.DepthTextureId,
                Graphics.PreparedSdkMotionTexture, output.ColorTextureIds[0], constants,
                oit ? buffers[1].ColorTextureIds[1] : 0, oit, primary.ColorTextureIds[motion]);
            if (!trial.Evaluate(eye, frame, out string? error))
            {
                trial.Failure = error ?? "SDK dispatch refused";
                return;
            }
            if (StereoTemporalProbeActive && stereoTemporalFault == "vendor-right-failure" &&
                stereoTemporalProbePair == 1 && eye == 1)
            {
                injectedUpscalerFailure = true;
                trial.Failure = "injected failure after right-eye SDK dispatch";
                return;
            }
            if (!Device.UpscaleDepthNearest(input.DepthTextureId, composite.DepthTextureId))
            {
                trial.Failure = "late overlay depth blit unsupported";
                return;
            }
            Graphics.UpscaledThisFrame = true;
            if (StereoTemporalProbeActive || trialPairs < 8 || constants.Reset)
                trialEyes[eye] = new
                {
                    eye, trial.Provider, trial.Quality, temporal.FrameId, stereoPhase,
                    plan.RenderWidth, plan.RenderHeight, plan.DisplayWidth, plan.DisplayHeight,
                    constants.Reset, constants.JitterX, constants.JitterY, constants.FovRadians,
                    frame.Color, frame.Depth, frame.MaterialMotionSource, frame.Motion, frame.Output,
                    frame.Composition, composite = composite.ColorTextureIds[0],
                    dlssFeature = trial.DlssFeature(eye),
                    exchange = trial.Provider == "fsr4" ? Device.StereoFsr4Exchange : null
                };
        }
        catch (Exception failure) { trial.Failure = failure.Message; }
    }

    private bool AcceptTrialEye(StereoProviderTrial trial)
    {
        if (trial.Failure == null && Graphics.UpscaledThisFrame && Graphics.UpscaledCompositeReady &&
            currentStereoPair?.ResetRevision == Temporal.StereoResetRevision) return true;
        failedEye = OpenXrEye;
        failedWidth = PrimaryTarget?.Width;
        failedHeight = PrimaryTarget?.Height;
        failureReason = trial.Failure ?? failureReason ?? "incomplete eye composition or reset";
        // Give demand-compiled motion pipelines a bounded warmup; SDK failures are terminal.
        if (trialPairs > 0 || OpenXrEye == 1 || ++trialWarmupFailures >= 8)
            trial.Failure ??= failureReason;
        platform.Logger.Warning("VulkanStory: stereo {0} trial rejected eye {1}: {2}; withholding pair.",
            trial.Provider, OpenXrEye, failureReason);
        return false;
    }

    private void ReportTrialPair(StereoProviderTrial trial, bool submitted, bool reusable)
    {
        if (submitted)
        {
            trialWarmupFailures = 0;
            trialPairs++;
        }
        if (trialPairs <= 8 || !stereoHistoryReusable || StereoTemporalProbeActive)
            platform.Logger.Notification("VulkanStory: stereo {0} trial submitted={1} reusable={2} eyes={3}",
                trial.Provider, submitted, reusable, System.Text.Json.JsonSerializer.Serialize(trialEyes));
    }
}
