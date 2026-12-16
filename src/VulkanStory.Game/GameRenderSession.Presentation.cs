using System.Diagnostics;
using System.Text.Json;
using Vintagestory.API.Client;
using VulkanStory.Settings;
using VulkanStory.Render.Vulkan.Core;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private string presentation = "Waiting for the first Vulkan frame.";
    private ImageStatus? imageStatus;
    internal string ImageStatusJson => JsonSerializer.Serialize(Volatile.Read(ref imageStatus));
    private long nextPresentationPublish;
    private string settingsAvailability = "{}";
    private bool? xessRuntimesInstalled;
    internal string SettingsAvailability => Volatile.Read(ref settingsAvailability);
    private void PublishSettingsAvailability()
    {
        // An empty object is reserved for an inactive renderer, not an all-supported device.
        var unavailable = new Dictionary<string, string> { ["Ready"] = "true" };
        foreach (var (provider, _) in RendererChoices.Get("Upscaler"))
            if (provider != "off")
            {
                string? reason = services.RendererSettings.StereoRendering ? "Not verified for VR" : upscalers?.Unavailable(provider);
                if (reason != null) unavailable["Upscaler." + provider] = reason;
            }
        foreach (var (provider, _) in RendererChoices.Get("FrameGeneration"))
        {
            if (provider == "off") continue;
            string? reason = services.RendererSettings.StereoRendering ? "Unavailable in VR" : frameGeneration?.Unavailable(provider);
            if (reason == null && provider == "dlss" && !Device.StreamlineFrameGenerationAvailable)
                reason = "Streamline DLSS-G and Reflex are unavailable";
            if (reason == null && provider == "fsr3" && Fsr3Native.TryLoad(out string? fsrFailure) == null)
                reason = fsrFailure ?? "FidelityFX frame generation is unavailable";
            if (reason == null && provider == "xess")
            {
                if (upscalers?.XessInteropAvailable != true) reason = "Vulkan/DX12 image sharing is unavailable";
                else if (!(xessRuntimesInstalled ??= new[] { "VulkanStoryXessFg.dll", "libxess_fg.dll", "libxell.dll" }.All(file =>
                    File.Exists(Path.Combine(NativeRuntimePaths.DirectoryContaining(file), file)))))
                    reason = "XeSS-FG runtimes are not installed";
                else reason = Device.XessProxyFailure;
            }
            if (reason != null) unavailable["FrameGeneration." + provider] = reason;
            if (frameGeneration?.MaximumMultiplier(provider) is uint maximum)
                unavailable["FrameGenerationMaximum." + provider] = maximum.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        Volatile.Write(ref settingsAvailability, JsonSerializer.Serialize(unavailable));
    }
    /// <summary>Atomically published last-rendered-frame status for ordinary Options; provider requests and actual evaluation/readiness remain distinct.</summary>
    internal string Presentation => Volatile.Read(ref presentation);
    /// <summary>Primary scene framebuffer when allocated and not disposed; otherwise null.</summary>
    private FrameBufferRef? PrimaryTarget => platform.FrameBuffers is { Count: > 0 } targets &&
        targets[0] is { Disposed: false } target ? target : null;

    private ImageStatus CaptureImageStatus(RendererSettings settings)
    {
        string? preset = settings.Upscaler == "dlss" ? settings.DlssPreset : null;
        if (!services.RendererSettings.StereoRendering)
        {
            string effective = Graphics.UpscaledThisFrame ? services.RendererSettings.EffectiveUpscaler : "off";
            string? refusal = settings.Upscaler == "off" || effective != "off" ? null :
                upscalers?.Unavailable(settings.Upscaler) ?? "Not evaluated this frame";
            ImageSize? size = Graphics.AllocatedUpscalerPlan is { } plan
                ? new(plan.RenderWidth, plan.RenderHeight, plan.DisplayWidth, plan.DisplayHeight)
                : PrimaryTarget is { } primary ? new(primary.Width, primary.Height, RenderExtent.Width, RenderExtent.Height) : null;
            return new(settings.Upscaler, settings.UpscalerQuality, preset, effective,
                effective == "off" ? null : settings.UpscalerQuality, refusal, false, true, null, null, size, null, null,
                Graphics.TaaResolvedThisFrame, Temporal.Snapshot().MotionValid, Graphics.TaaHistoryValid);
        }

        ImageSize Eye(int eye)
        {
            var plan = Graphics.EyePlan(eye);
            return new(plan.Raster.Width, plan.Raster.Height, plan.Display.Width, plan.Display.Height);
        }
        bool allocated = Device.OpenXr != null && PrimaryTarget != null && Graphics.EyePlan(0).Raster.Width > 0 &&
            Graphics.EyePlan(1).Raster.Width > 0;
        bool submitted = stereoSubmittedTaa.HasValue;
        var controlled = Graphics.StereoUpscaler;
        string provider = submitted ? controlled?.Provider ?? stereoSelection.Selected ?? "off" : "off";
        string? requested = controlled?.Provider ?? RequestedStereoProvider;
        string? reason = controlled == null && requested != null && stereoProviderAttempted
            ? $"Controlled {requested}: {stereoProviderDecline ?? "unavailable"}"
            : !submitted ? controlled?.Failure ?? failureReason :
                controlled != null ? null : stereoSelection.DeclineReason;
        return new(settings.Upscaler, settings.UpscalerQuality, preset, provider,
            provider == "off" ? null : controlled?.Quality ?? stereoPlan.SimulatedQuality,
            reason, true, submitted, requested, requested == null ? null : controlled?.Quality ?? RequestedStereoQuality,
            null, allocated ? Eye(0) : null, allocated ? Eye(1) : null,
            stereoSubmittedTaa == true, stereoSubmittedMotionValid, submittedStereoHistory != null);
    }
    /// <summary>Publishes last-frame requested/effective provider, motion, AO and controller status for the ordinary settings UI.</summary>
    /// <remarks>Ordinary play publishes about four times per second. Harness and runtime-diagnostic runs keep per-frame text for evidence.</remarks>
    private void PublishPresentation()
    {
        // The text is read by Options, the status command and diagnostics; it
        // does not need rebuilding (string concatenation, P/Invoke) every frame.
        if (!StereoTemporalProbeActive && !HeadlessHarnessOptions.Active && !DiagnosticsEnabled())
        {
            long now = Stopwatch.GetTimestamp();
            if (now < nextPresentationPublish) return;
            nextPresentationPublish = now + Stopwatch.Frequency / 4;
        }
        RendererSettings settings = services.RendererSettings.Settings;
        PublishSettingsAvailability();
        var image = CaptureImageStatus(settings);
        string fg = frameGeneration!.EffectiveProvider + ": " + frameGeneration.PreparationStatus;
        string text = "Last rendered frame\n" + image.Diagnostics() + "\n" +
            "Frame generation requested: " + settings.FrameGeneration + "; " + fg + "\n" +
            "Low latency requested: " + settings.LowLatencyMode +
                (Device.XessRequiresLowLatency ? "; XeLL On (required by XeSS-FG presenter)" : "") + "\n" +
            "AO: " + (Graphics.AmbientOcclusionShadersUseGtao ? "GTAO" : "SSAO / off") + "\n" +
            "Controller: " + (settings.ControllerEnabled ? controllers?.Status ?? "not initialized" : "disabled");
        if (settings.FrameGeneration != "off")
        {
            uint configured = frameGeneration.ConfiguredGeneratedFrames;
            text += "\nFG multiplier requested: " + settings.FrameGenerationMultiplier +
                "x; configured: " + (configured > 0 ? (configured + 1) + "x" : "inactive");
            if (settings.FrameGeneration == "fsr3")
                text += "\nFSR3 multiplier limit: 2x";
            else if (frameGeneration.LastReportedSdkGeneratedLimit is uint limit)
                text += "\nLast reported FG multiplier limit: " + (limit + 1) + "x";
            else
                text += "\nFG multiplier limit: not reported yet";
        }
        if (settings.FrameGeneration == "dlss")
        {
            text += "\nDLSS-G reported presents: " + frameGeneration.ActualDlssPresents;
            if (frameGeneration.LastDlssState is { } state)
                text += "\nSDK generated-frame limit: " + state.MaximumGenerated +
                    "; minimum dimension: " + state.MinimumSize +
                    "; VSync: " + (state.VsyncSupport == 1 ? "supported" : state.VsyncSupport == 0 ? "unsupported" : "unknown");
        }
        if (Device.OpenXrEnabled) text += "\n" + Device.OpenXrStatus;
        Volatile.Write(ref imageStatus, image);
        Volatile.Write(ref presentation, text);
    }
    private void ClearPresentation()
    {
        Volatile.Write(ref imageStatus, null);
        Volatile.Write(ref presentation, "No active world output. Frame generation is off.");
        nextPresentationPublish = 0; // The next rendered frame republishes, as before throttling.
    }
}
