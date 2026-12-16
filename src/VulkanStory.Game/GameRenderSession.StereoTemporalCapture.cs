using System.Text.Json;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    internal static readonly bool StereoTemporalCaptureEnabled = HeadlessHarnessOptions.FrameDirectory != null &&
        Environment.GetEnvironmentVariable("VULKANSTORY_STEREO_TEMPORAL_CAPTURE") == "1";
    private static readonly string? stereoTemporalFault = StereoTemporalCaptureEnabled
        ? Environment.GetEnvironmentVariable("VULKANSTORY_STEREO_TEMPORAL_FAULT") : null;
    // Explicit trial overrides take precedence without modifying the saved choice.
    private static readonly string? requestedProvider = Environment.GetEnvironmentVariable("VULKANSTORY_STEREO_SR_TRIAL");
    private static readonly string RequestedStereoQuality =
        Environment.GetEnvironmentVariable("VULKANSTORY_STEREO_SR_QUALITY") ?? "quality";
    private static string? RequestedStereoProvider => (stereoTemporalFault == null ||
        (HeadlessHarnessOptions.Stereo && stereoTemporalFault is "vendor-right-failure" or "vendor-first-motion")) &&
        requestedProvider is "dlss" or "xess" or "fsr3" or "fsr4" ? requestedProvider : null;
    private static string? ProbeQuality => HeadlessHarnessOptions.Stereo ? stereoTemporalFault switch
    {
        "simulated-native" => "native",
        "simulated-quality" => "quality",
        "simulated-performance" => "performance",
        _ => null
    } : null;
    private static bool SimulatedStereoUpscalerRequest => ProbeQuality != null || (HeadlessHarnessOptions.Stereo &&
        stereoTemporalFault is ("upscaler-unavailable" or "upscaler-unavailable-spatial" or "upscaler-right-failure"));

    internal static string? InitialStereoQuality => HeadlessHarnessOptions.Stereo && stereoTemporalFault == "upscaler-right-failure"
        ? "quality" : ProbeQuality is "quality" or "performance" ? ProbeQuality : null;

    internal static bool SimulatedUiComparison(XrRuntime? runtime) =>
        runtime is SimulatedXrRuntime && (ProbeQuality != null ||
            (StereoTemporalCaptureEnabled && stereoTemporalFault == null));

    private void ApplySimulatedTargets(XrRuntime xr)
    {
        if (xr is not SimulatedXrRuntime || InitialStereoQuality == null) return;
        string? quality = nativeRecoveryPending ? null : RequestedProbeQuality;
        if (Graphics.StereoReconstructionQuality == quality) return;
        Graphics.StereoReconstructionQuality = quality;
        platform.RebuildFrameBuffers();
    }

    private bool capturedComparisonPanel, comparisonOpened;

    private string? BeginComparison(int eye, bool dialog, bool pointer)
    {
        if (StereoTemporalProbeActive && ReconstructionRecovery && stereoTemporalProbePair >= 2)
            CaptureComparison($"recovery-{stereoTemporalProbePair}", eye, "before");
        if (!SimulatedUiComparison(Device.OpenXr)) return null;
        string? layer = stereoTemporalProbePair == 2 && !dialog && StereoTemporalProbeActive ? "hud" :
            stereoTemporalProbePair >= StereoTemporalProbeLimit && !capturedComparisonPanel &&
            dialog && pointer ? "panel" : null;
        if (layer != null) CaptureComparison(layer, eye, "before");
        return layer;
    }

    private void CaptureComparison(string layer, int eye, string stage)
    {
        var image = ReadCaptureTarget();
        WriteHeadlessPng(Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{layer}-eye{eye}-{stage}.png"),
            image.Width, image.Height, image.Pixels);
        if (layer == "panel" && eye == 1 && stage == "after") capturedComparisonPanel = true;
    }

    private int worldAdvances;
    internal void ObserveWorldAdvance() => worldAdvances++;
    private readonly object?[] stereoTemporalEyes = new object?[2];
    private readonly object?[] providerEyes = new object?[2];

    private void ReportProviderPair(StereoUpscalerPair provider, bool submitted, bool reusable)
    {
        if (providerPairs <= 8 || !stereoHistoryReusable || StereoTemporalProbeActive)
            platform.Logger.Notification("VulkanStory: stereo {0} submitted={1} reusable={2} eyes={3}",
                provider.Provider, submitted, reusable, JsonSerializer.Serialize(providerEyes));
    }
    private int stereoTemporalProbePair;
    private string? injectedStereoEyeFault;
    private string? desktopGenerationBefore;
    private bool stereoTemporalCaptureThisPair, injectedUpscalerFailure;
    private bool droppedFirstStereoWorldSubmission, observedFirstStereoWorldSubmission;

    private bool StereoTemporalProbeActive => stereoTemporalCaptureThisPair;
    private bool ProbeStereoProviderUnavailable => SimulatedStereoUpscalerRequest &&
        stereoTemporalFault is "upscaler-unavailable" or "upscaler-unavailable-spatial";
    private bool StereoTemporalRecoveryProbe => stereoTemporalFault is "taa-decline" or "motion-incomplete" or "missing-terrain" or "upscaler-right-failure";
    internal bool ProbeMissingTerrain()
    {
        if (!StereoTemporalProbeActive || stereoTemporalFault != "missing-terrain" || stereoTemporalProbePair < 2) return false;
        injectedStereoEyeFault = stereoTemporalFault;
        return true;
    }
    private bool ReconstructionRecovery => stereoTemporalFault == "upscaler-right-failure";
    private string? RequestedProbeQuality => ReconstructionRecovery && stereoTemporalProbePair >= 11
        ? "performance" : InitialStereoQuality;
    private int StereoTemporalProbeLimit => ReconstructionRecovery ? 13 : stereoTemporalFault == "taa-decline" ? 11 : 8;
    private bool ProbeCutsStereoHistory => !StereoTemporalRecoveryProbe && stereoTemporalProbePair == 3;
    private bool ProbeDropsRightEye => !StereoTemporalRecoveryProbe && stereoTemporalProbePair == 5;
    private bool ProbeDeniesStereoTaaPreparation => StereoTemporalProbeActive && stereoTemporalFault == "upscaler-unavailable-spatial";

    private bool ProbeDeclinesStereoTaaResolve()
    {
        if (!StereoTemporalProbeActive || OpenXrEye != 1) return false;
        if (stereoTemporalFault == "motion-incomplete" && stereoTemporalProbePair == 1)
        {
            injectedStereoEyeFault = stereoTemporalFault;
            Temporal.PublishMotionCoverage(false);
        }
        if (stereoTemporalFault != "taa-decline" || stereoTemporalProbePair is not (1 or 4)) return false;
        injectedStereoEyeFault = stereoTemporalFault;
        return true;
    }

    private void ProbeInitialMotion(int eye)
    {
        if (!StereoTemporalProbeActive || stereoTemporalFault != "vendor-first-motion" ||
            stereoTemporalProbePair != 0 || eye != 0) return;
        injectedStereoEyeFault = stereoTemporalFault;
        Temporal.PublishMotionCoverage(false);
    }

    private bool ProbeRejectsProviderDispatch(int eye)
    {
        if (!StereoTemporalProbeActive || stereoTemporalFault != "vendor-right-failure" ||
            stereoTemporalProbePair != 1 || eye != 1) return false;
        injectedUpscalerFailure = true;
        return true;
    }

    private bool ProbeRejectsStereoUpscalerEye()
    {
        if (!StereoTemporalProbeActive || stereoTemporalFault != "upscaler-right-failure" ||
            stereoTemporalProbePair != 1 || OpenXrEye != 1 || stereoRenderedEyes != 1 ||
            Graphics.StereoReconstructionQuality == null)
            return false;
        injectedUpscalerFailure = true;
        return true;
    }

    private bool DropFirstStereoWorldSubmission(bool hold)
    {
        if (stereoTemporalFault != "first-world" || droppedFirstStereoWorldSubmission || hold ||
            !worldPairComposedThisFrame || !frontEndPanelRetained || Device.OpenXr is not SimulatedXrRuntime simulated)
            return false;
        // The world pair was composed; reject the projection at the submission
        // seam, not in the composition path that can still draw the loading panel.
        simulated.DiscardProjection();
        droppedFirstStereoWorldSubmission = true;
        return true;
    }

    private void CaptureFirstStereoWorldSubmission(bool injectedDrop, bool submitted)
    {
        if (!droppedFirstStereoWorldSubmission || observedFirstStereoWorldSubmission || (!injectedDrop && !submitted))
            return;
        string directory = HeadlessHarnessOptions.FrameDirectory!;
        Directory.CreateDirectory(directory);
        File.AppendAllText(Path.Combine(directory, "stereo-temporal-first-world.jsonl"),
            JsonSerializer.Serialize(new { injectedDrop, submitted, frontEndPanelRetained }) + Environment.NewLine);
        observedFirstStereoWorldSubmission = submitted;
    }

    private void BeginStereoTemporalCapture(XrRuntime xr, ClientMain client)
    {
        if (Graphics.StereoUpscaler != null) Array.Clear(providerEyes);
        if (SimulatedUiComparison(xr) && stereoTemporalProbePair == StereoTemporalProbeLimit && !comparisonOpened)
        {
            comparisonOpened = true;
            scenarioGui ??= new();
            var inventory = scenarioGui.LoadedGuis(client)!.OfType<GuiDialogInventory>().Single();
            if (!inventory.IsOpened() && !inventory.TryOpen())
                throw new InvalidOperationException("Stereo comparison inventory did not open.");
        }
        stereoTemporalCaptureThisPair = StereoTemporalCaptureEnabled && diagnosticWorldReady &&
            (stereoAttempt != null || (RequestedStereoProvider == null &&
                (stereoTemporalFault != null || services.RendererSettings.Settings.Upscaler == "off"))) &&
            composition?.Holding != true &&
            stereoTemporalProbePair < StereoTemporalProbeLimit && xr is SimulatedXrRuntime;
        if (!stereoTemporalCaptureThisPair) return;
        desktopGenerationBefore = services.RendererSettings.Settings.FrameGeneration;
        if (stereoTemporalProbePair == 0) Directory.CreateDirectory(HeadlessHarnessOptions.FrameDirectory!);
        Array.Clear(stereoTemporalEyes);
        worldAdvances = 0;
        injectedUpscalerFailure = false;
        injectedStereoEyeFault = null;
        var simulated = (SimulatedXrRuntime)xr;
        if (ReconstructionRecovery)
        {
            if (stereoTemporalProbePair == 5) simulated.AdvanceSessionGeneration();
            if (stereoTemporalProbePair == 7) simulated.SetRightEyeFov(.85f);
            if (stereoTemporalProbePair == 9) Temporal.RequestHistoryReset(EnumTemporalResetReason.WorldLoad);
        }
        // Small tracked turns between samples, then withhold the right eye at submission.
        simulated.SetHeadYaw(stereoTemporalProbePair * .012f);
        simulated.DropRightEyeThisFrame = ProbeDropsRightEye;
        if (ProbeCutsStereoHistory)
            Temporal.RequestHistoryReset(EnumTemporalResetReason.Teleport);
    }

    private void CaptureStereoTemporalEye(int eye, bool motionValid)
    {
        if (!StereoTemporalProbeActive) return;
        var image = ReadCaptureTarget();
        string prefix = $"stereo-temporal-{stereoTemporalProbePair:D4}";
        WriteHeadlessPng(Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{prefix}-eye{eye}.png"),
            image.Width, image.Height, image.Pixels);
        bool taa = Graphics.TaaResolvedThisFrame;
        bool simulated = stereoPlan.SimulatedQuality != null;
        bool recoverySample = ReconstructionRecovery && stereoTemporalProbePair is 2 or 3 or 4 or 5 or 7 or 9 or 11;
        bool sdk = stereoPlan.Provider != null && Graphics.UpscaledThisFrame;
        if ((taa || sdk) && (stereoTemporalProbePair is 1 or 2 || recoverySample || ((simulated || sdk) && ProbeCutsStereoHistory)) && PrimaryTarget is { } primary &&
            Device.ReadTextureForParity(primary.ColorTextureIds[Graphics.FrameState.MotionAttachment]) is { } motion &&
            Device.ReadTextureForParity(primary.DepthTextureId) is { } depth)
        {
            string directory = Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{prefix}-eye{eye}-inputs");
            HeadlessParityDump.Write(directory, 0, "Primary", "motion", motion);
            HeadlessParityDump.Write(directory, 0, "Primary", "depth", depth);
            if (sdk && Device.ReadTextureForParity(Graphics.PreparedSdkMotionTexture) is { } prepared)
                HeadlessParityDump.Write(directory, 2, "SDK", "motion", prepared);
            if ((simulated || sdk || recoverySample) && Device.ReadTextureForParity(primary.ColorTextureIds[0]) is { } color &&
                Device.ReadTextureForParity(Graphics.PostSceneTexture()) is { } history)
            {
                HeadlessParityDump.Write(directory, 0, "Primary", "color", color);
                HeadlessParityDump.Write(directory, 1, "History", "color", history);
            }
        }
        var recommended = Device.OpenXr!.EyeExtent(eye);
        var player = eyeClient?.EntityPlayer?.Pos;
        stereoTemporalEyes[eye] = new
        {
            image.Width, image.Height,
            recommendedWidth = recommended.Width, recommendedHeight = recommended.Height,
            displayTime = Device.OpenXr!.FrameTimeSeconds,
            worldPlayer = player == null ? null : new { player.Dimension, player.X, player.Y, player.Z },
            internalWidth = PrimaryTarget?.Width,
            internalHeight = PrimaryTarget?.Height,
            upscaled = Graphics.UpscaledThisFrame,
            dispatch = sdk ? providerEyes[eye] : null,
            consumedStereoTerrain = eye == 1 && Graphics.ConsumedStereoTerrain,
            motionValid,
            taa,
            resolve = taa ? Graphics.TaaResolveCapture : null
        };
    }

    private void CaptureStereoTemporalOutcome(bool submitted, bool reusable)
    {
        if (!StereoTemporalProbeActive) return;
        // Start the failure sequence with a completed reduced pair, not pipeline warmup.
        if (stereoTemporalProbePair == 0 && injectedStereoEyeFault != "vendor-first-motion" &&
            ((ReconstructionRecovery && (!reusable || stereoPlan.SimulatedQuality == null)) ||
             (stereoPlan.Provider is { Failure: null } && !reusable)))
        {
            stereoTemporalCaptureThisPair = false;
            return;
        }
        string prefix = $"stereo-temporal-{stereoTemporalProbePair:D4}";
        File.WriteAllText(Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{prefix}.json"),
            JsonSerializer.Serialize(new
            {
                submitted, reusable, selectedTaa = stereoPlan.Taa, requestedTaa = services.RendererSettings.Settings.Taa,
                requestedUpscaler = stereoSelection.Provider,
                requestedQuality = stereoSelection.Quality,
                probeQuality = stereoPlan.Provider?.Quality ?? stereoPlan.SimulatedQuality ?? ProbeQuality ?? "native",
                worldAdvances, failedEye, failedWidth, failedHeight, failureReason,
                sessionGeneration = Device.OpenXr!.SessionGeneration,
                worldLoadReset = ReconstructionRecovery && stereoTemporalProbePair == 9,
                selectedUpscaler = stereoSelection.Selected,
                declineReason = stereoSelection.DeclineReason,
                desktopUpscalerAfter = services.RendererSettings.Settings.Upscaler,
                desktopQualityAfter = services.RendererSettings.Settings.UpscalerQuality,
                requestedFrameGeneration = desktopGenerationBefore,
                desktopFrameGenerationAfter = services.RendererSettings.Settings.FrameGeneration,
                stereoFrameGeneration = frameGeneration!.RequestedProvider,
                effectiveFrameGeneration = frameGeneration.EffectiveProvider,
                hostGeneratedPresents = Interlocked.Read(ref hostGeneratedPresents),
                stereoUpscalerRequested = services.RendererSettings.StereoUpscalerRequested, injectedUpscalerFailure,
                renderedEyes = stereoRenderedEyes,
                presentation = Presentation,
                injectedCut = ProbeCutsStereoHistory, injectedDrop = ProbeDropsRightEye, injectedStereoEyeFault,
                eyes = stereoTemporalEyes
            }));
        stereoTemporalProbePair++;
        if (stereoTemporalProbePair == StereoTemporalProbeLimit) ((SimulatedXrRuntime)Device.OpenXr!).SetHeadYaw(0);
        stereoTemporalCaptureThisPair = false;
    }
}
