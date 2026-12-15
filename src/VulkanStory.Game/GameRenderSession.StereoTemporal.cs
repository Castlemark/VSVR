using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using Vintagestory.Client;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private readonly record struct EyeProjection(
        (int Width, int Height) Extent, float Left, float Right, float Up, float Down)
    {
        internal static EyeProjection Read(XrRuntime xr, int eye)
        {
            var view = xr.Eye(eye);
            return new(xr.EyeExtent(eye), view.AngleLeft, view.AngleRight, view.AngleUp, view.AngleDown);
        }

        internal bool Compatible(EyeProjection other) => Extent == other.Extent &&
            Math.Abs(Left - other.Left) <= 0.0001f && Math.Abs(Right - other.Right) <= 0.0001f &&
            Math.Abs(Up - other.Up) <= 0.0001f && Math.Abs(Down - other.Down) <= 0.0001f;
    }

    private sealed record StereoContinuity(XrRuntime Runtime, uint Session, ClientMain Client,
        int Dimension, float Near, float Far, float Fov, EyeProjection Left, EyeProjection Right, uint ResetRevision)
    {
        internal bool Compatible(StereoContinuity other) => ReferenceEquals(Runtime, other.Runtime) &&
            Session == other.Session && ReferenceEquals(Client, other.Client) && Dimension == other.Dimension &&
            Near == other.Near && Far == other.Far && Fov == other.Fov && ResetRevision == other.ResetRevision &&
            Left.Compatible(other.Left) && Right.Compatible(other.Right);
    }

    private StereoContinuity? submittedStereoHistory, currentStereoPair, stereoTaaRetryPair;
    private int stereoPhase, stereoRenderedEyes;
    private int stereoTaaRetryDelay, stereoTaaSpatialPairsRemaining;
    private float stereoPairDelta;
    private bool stereoPairTaa, stereoHistoryReusable, stereoPairTaaDeclined;
    private bool stereoPairMotionValid, stereoSubmittedMotionValid;
    private bool? stereoSubmittedTaa;
    private readonly record struct StereoSelection(string Provider, string Quality, string Selected, string? Unavailable)
    {
        internal string? DeclineReason => Provider == "off" || Selected == "simulated" ? null : Unavailable == null
            ? "not verified for VR" : $"not verified for VR; {Unavailable}";
    }
    private StereoSelection stereoSelection;

    private void SelectStereoUpscaler(RendererSettingsState settings)
    {
        var desktop = settings.Settings;
        // Device availability is diagnostic only. No provider has passed stereo
        // validation; retain the renderer's native gate without planning a desktop context.
        string? unavailable = ProbeStereoProviderUnavailable ? "simulated provider unavailable" :
            desktop.Upscaler == "off" ? null : upscalers!.Unavailable(desktop.Upscaler);
        string selected = SimulatedReconstruction(Device.OpenXr) ? "simulated" : settings.EffectiveUpscaler;
        var next = new StereoSelection(desktop.Upscaler, desktop.UpscalerQuality, selected, unavailable);
        if (next == stereoSelection) return;
        stereoSelection = next;
        if (next.DeclineReason is { } reason)
            platform.Logger.Notification("VulkanStory: stereo upscaler {0} / {1} declined: {2}; rendering both eyes natively.",
                next.Provider, next.Quality, reason);
    }

    private void BeginStereoTemporalPair(XrRuntime xr, ClientMain client, float delta)
    {
        BeginStereoTemporalCapture(xr);
        if (SimulatedUiComparison(xr) && stereoTemporalProbePair == StereoTemporalProbeLimit && !comparisonOpened)
        {
            comparisonOpened = true;
            scenarioGui ??= new();
            var inventory = scenarioGui.LoadedGuis(client)!.OfType<GuiDialogInventory>().Single();
            if (!inventory.IsOpened() && !inventory.TryOpen())
                throw new InvalidOperationException("Stereo comparison inventory did not open.");
        }
        var settings = services.RendererSettings;
        SelectStereoUpscaler(settings);
        stereoPairMotionValid = true;
        stereoPairTaaDeclined = false;
        var camera = client.MainCamera;
        currentStereoPair = new(xr, xr.SessionGeneration, client, client.EntityPlayer?.Pos.Dimension ?? 0,
            camera.ZNear, camera.ZFar, camera.Fov, EyeProjection.Read(xr, 0), EyeProjection.Read(xr, 1),
            Temporal.StereoResetRevision);
        bool taaRequested = (stereoSelection.Selected is "off" or "simulated") && settings.EffectiveTaa &&
            platform.DoPostProcessingEffects && GameFramebufferBindings.OffscreenEnabled(platform);
        if (!taaRequested || stereoTaaRetryPair?.Compatible(currentStereoPair) != true)
            ClearStereoTaaBackoff();
        bool waitingToRetry = stereoTaaSpatialPairsRemaining > 0;
        if (waitingToRetry) stereoTaaSpatialPairsRemaining--;
        stereoPairTaa = taaRequested && !waitingToRetry &&
            !ProbeDeniesStereoTaaPreparation && Graphics.PrepareStereoTaa();
        stereoPairDelta = delta;
        stereoHistoryReusable = stereoPairTaa && submittedStereoHistory?.Compatible(currentStereoPair) == true;
        if (stereoHistoryReusable) stereoPhase = (stereoPhase + 1) % 8;
        else
        {
            stereoPhase = 0;
            Graphics.ResetStereoTaaHistory();
            if (stereoPairTaa) Temporal.ResetStereoHistory(EnumTemporalResetReason.CameraHistoryLost);
        }
    }

    private bool AcceptStereoEyeReconstruction()
    {
        if (stereoSelection.Selected == "simulated" && (!Graphics.UpscaledThisFrame || !Graphics.UpscaledCompositeReady))
            return false;
        if (stereoPairTaa && !Graphics.TaaResolvedThisFrame)
        {
            // This eye already rasterized with jitter. Do not mix it with a
            // reconstructed eye or replay/advance the world again.
            stereoPairTaaDeclined = eyeSceneComposed;
            return false;
        }
        if (stereoPairTaa && stereoHistoryReusable && !Graphics.TaaReadHistoryThisFrame)
            return false; // A cut discovered after Begin: restart both at phase zero.

        return !ProbeRejectsStereoUpscalerEye();
    }

    private void FinishStereoTemporalPair(bool submitted)
    {
        stereoSubmittedTaa = submitted ? stereoPairTaa : null;
        stereoSubmittedMotionValid = submitted && stereoRenderedEyes == 2 && stereoPairMotionValid;
        bool reusable = submitted && stereoPairTaa && stereoRenderedEyes == 2 &&
            currentStereoPair?.ResetRevision == Temporal.StereoResetRevision;
        submittedStereoHistory = reusable ? currentStereoPair : null;
        if (!reusable) Graphics.ResetStereoTaaHistory();
        if (reusable) ClearStereoTaaBackoff();
        else if (stereoPairTaaDeclined && currentStereoPair is { } pair)
        {
            // Unresolved jittered eyes cannot be replayed. Give spatial rendering
            // 2, then 4, then at most 8 world-pair attempts between TAA retries.
            stereoTaaRetryPair = pair;
            stereoTaaRetryDelay = Math.Clamp(stereoTaaRetryDelay * 2, 2, 8);
            stereoTaaSpatialPairsRemaining = stereoTaaRetryDelay;
        }
        currentStereoPair = null;
    }

    private void ClearStereoTaaBackoff()
    {
        stereoTaaRetryPair = null;
        stereoTaaRetryDelay = stereoTaaSpatialPairsRemaining = 0;
    }

    private bool StereoEyeMotionValid()
    {
        var frame = Temporal.Snapshot();
        return frame.FrameId == Device.LatencyFrameId && frame.MotionValid;
    }
}
