using System.Text.Json;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    internal static readonly bool StereoTemporalCaptureEnabled = HeadlessHarnessOptions.FrameDirectory != null &&
        Environment.GetEnvironmentVariable("VULKANSTORY_STEREO_TEMPORAL_CAPTURE") == "1";
    private static readonly string? stereoTemporalFault = StereoTemporalCaptureEnabled
        ? Environment.GetEnvironmentVariable("VULKANSTORY_STEREO_TEMPORAL_FAULT") : null;
    private readonly object?[] stereoTemporalEyes = new object?[2];
    private int stereoTemporalProbePair;
    private bool stereoTemporalCaptureThisPair;
    private bool droppedFirstStereoWorldSubmission, observedFirstStereoWorldSubmission;

    private bool StereoTemporalProbeActive => stereoTemporalCaptureThisPair;
    private int StereoTemporalProbeCut => stereoTemporalFault == "taa-decline" ? 4 : 3;
    private bool ProbeDeclinesStereoTaa => StereoTemporalProbeActive && stereoTemporalFault == "taa-decline" &&
        OpenXrEye == 1 && stereoTemporalProbePair is >= 1 and <= 3;

    private bool DropFirstStereoWorldSubmission(bool hold)
    {
        if (stereoTemporalFault != "first-world" || droppedFirstStereoWorldSubmission || hold ||
            !worldPairCopiedThisFrame || !frontEndPanelRetained || Device.OpenXr is not SimulatedXrRuntime simulated)
            return false;
        // The world copies were recorded; reject the projection at the submission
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

    private void BeginStereoTemporalCapture(XrRuntime xr)
    {
        stereoTemporalCaptureThisPair = StereoTemporalCaptureEnabled && diagnosticWorldReady &&
            composition?.Holding != true && stereoTemporalProbePair < 8 && xr is SimulatedXrRuntime;
        if (!stereoTemporalCaptureThisPair) return;
        if (stereoTemporalProbePair == 0) Directory.CreateDirectory(HeadlessHarnessOptions.FrameDirectory!);
        Array.Clear(stereoTemporalEyes);
        var simulated = (SimulatedXrRuntime)xr;
        // Small tracked turns between samples, then let the ordinary runtime copy
        // contract observe a missing right eye after both raster passes completed.
        simulated.SetHeadYaw(stereoTemporalProbePair * .012f);
        simulated.DropRightCopyThisFrame = stereoTemporalProbePair == 5;
        if (stereoTemporalProbePair == StereoTemporalProbeCut)
            Temporal.RequestHistoryReset(EnumTemporalResetReason.Teleport);
    }

    private void CaptureStereoTemporalEye(int eye)
    {
        if (!StereoTemporalProbeActive) return;
        var image = ReadCaptureTarget();
        string prefix = $"stereo-temporal-{stereoTemporalProbePair:D4}";
        WriteHeadlessPng(Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{prefix}-eye{eye}.png"),
            image.Width, image.Height, image.Pixels);
        bool taa = Graphics.TaaResolvedThisFrame;
        if (taa && (stereoTemporalProbePair is 1 or 2) && PrimaryTarget is { } primary &&
            Device.ReadTextureForParity(primary.ColorTextureIds[Graphics.FrameState.MotionAttachment]) is { } motion &&
            Device.ReadTextureForParity(primary.DepthTextureId) is { } depth)
        {
            string directory = Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{prefix}-eye{eye}-inputs");
            HeadlessParityDump.Write(directory, 0, "Primary", "motion", motion);
            HeadlessParityDump.Write(directory, 0, "Primary", "depth", depth);
        }
        stereoTemporalEyes[eye] = new
        {
            image.Width, image.Height,
            taa,
            resolve = taa ? Graphics.TaaResolveCapture : null
        };
    }

    private void CaptureStereoTemporalOutcome(bool submitted, bool reusable)
    {
        if (!StereoTemporalProbeActive) return;
        string prefix = $"stereo-temporal-{stereoTemporalProbePair:D4}";
        File.WriteAllText(Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{prefix}.json"),
            JsonSerializer.Serialize(new
            {
                submitted, reusable, selectedTaa = stereoPairTaa, requestedTaa = services.RendererSettings.Settings.Taa,
                renderedEyes = stereoRenderedEyes,
                injectedCut = stereoTemporalProbePair == StereoTemporalProbeCut, injectedDrop = stereoTemporalProbePair == 5,
                eyes = stereoTemporalEyes
            }));
        stereoTemporalProbePair++;
        if (stereoTemporalProbePair == 8) ((SimulatedXrRuntime)Device.OpenXr!).SetHeadYaw(0);
        stereoTemporalCaptureThisPair = false;
    }
}
