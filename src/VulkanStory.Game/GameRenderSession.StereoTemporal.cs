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
        int Dimension, float Near, float Far, float Fov, EyeProjection Left, EyeProjection Right, uint ResetRevision,
        string Provider, string? Quality)
    {
        internal bool Compatible(StereoContinuity other) => ReferenceEquals(Runtime, other.Runtime) &&
            Session == other.Session && ReferenceEquals(Client, other.Client) && Dimension == other.Dimension &&
            Near == other.Near && Far == other.Far && Fov == other.Fov && ResetRevision == other.ResetRevision &&
            Provider == other.Provider && Quality == other.Quality &&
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
        internal string? DeclineReason => Provider == "off" || Selected != "off" ? null : Unavailable == null
            ? "not verified for VR" : $"not verified for VR; {Unavailable}";
    }
    private StereoSelection stereoSelection;
    private bool nativeRecoveryPending;
    private int? failedEye, failedWidth, failedHeight;
    private string? failureReason;

    private void ApplyStereoRecoveryTargets()
    {
        if (Device.OpenXr is not SimulatedXrRuntime || InitialStereoQuality == null) return;
        string? quality = nativeRecoveryPending ? null : RequestedProbeQuality;
        if (Graphics.StereoReconstructionQuality == quality) return;
        Graphics.StereoReconstructionQuality = quality;
        platform.RebuildFrameBuffers();
    }

    private void SelectStereoUpscaler(RendererSettingsState settings)
    {
        var desktop = settings.Settings;
        if (Graphics.StereoTrial is { } trial)
        {
            stereoSelection = new(desktop.Upscaler, desktop.UpscalerQuality, trial.Provider, null);
            return;
        }
        // Device availability is diagnostic only. No provider has passed stereo
        // validation; retain the renderer's native gate without planning a desktop context.
        string? unavailable = ProbeStereoProviderUnavailable ? "simulated provider unavailable" :
            desktop.Upscaler == "off" ? null : upscalers!.Unavailable(desktop.Upscaler);
        string selected = Graphics.StereoReconstructionQuality != null ? "simulated" : settings.EffectiveUpscaler;
        var next = new StereoSelection(desktop.Upscaler, desktop.UpscalerQuality, selected, unavailable);
        if (next == stereoSelection) return;
        stereoSelection = next;
        if (next.DeclineReason is { } reason)
            platform.Logger.Notification("VulkanStory: stereo upscaler {0} / {1} declined: {2}; rendering both eyes natively.",
                next.Provider, next.Quality, reason);
    }

    private void BeginStereoTemporalPair(XrRuntime xr, ClientMain client, float delta)
    {
        failedEye = failedWidth = failedHeight = null;
        failureReason = null;
        if (Graphics.StereoTrial != null) Array.Clear(trialEyes);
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
            Temporal.StereoResetRevision, stereoSelection.Selected, Graphics.StereoTrial?.Quality ?? Graphics.StereoReconstructionQuality);
        bool taaRequested = (stereoSelection.Selected is "off" or "simulated") && settings.EffectiveTaa &&
            platform.DoPostProcessingEffects && GameFramebufferBindings.OffscreenEnabled(platform);
        if (!taaRequested || stereoTaaRetryPair?.Compatible(currentStereoPair) != true)
            ClearStereoTaaBackoff();
        bool waitingToRetry = stereoTaaSpatialPairsRemaining > 0;
        if (waitingToRetry) stereoTaaSpatialPairsRemaining--;
        stereoPairTaa = taaRequested && !waitingToRetry &&
            !ProbeDeniesStereoTaaPreparation && Graphics.PrepareStereoTaa();
        stereoPairDelta = delta;
        stereoHistoryReusable = StereoTemporalActive && submittedStereoHistory?.Compatible(currentStereoPair) == true;
        if (stereoHistoryReusable) stereoPhase = (stereoPhase + 1) % (Graphics.StereoTrial?.Phases ?? 8);
        else
        {
            stereoPhase = 0;
            Graphics.ResetStereoTaaHistory();
            if (StereoTemporalActive) Temporal.ResetStereoHistory(EnumTemporalResetReason.CameraHistoryLost);
        }
    }

    private bool AcceptStereoEyeReconstruction()
    {
        if (Graphics.StereoTrial is { } trial)
            return AcceptTrialEye(trial);
        if (stereoSelection.Selected == "simulated" && (!Graphics.UpscaledThisFrame || !Graphics.UpscaledCompositeReady ||
            (stereoHistoryReusable && !Graphics.TaaReadHistoryThisFrame)))
        {
            failedEye = OpenXrEye;
            failedWidth = PrimaryTarget?.Width;
            failedHeight = PrimaryTarget?.Height;
            failureReason = !stereoPairTaa ? "resolve unavailable" : !Graphics.UpscaledThisFrame ? Graphics.TaaReadiness :
                !Graphics.UpscaledCompositeReady ? "composite unavailable" : "history interrupted";
            platform.Logger.Warning("VulkanStory: stereo reconstruction failed for eye {0}: {1}; dropping pair, next pair native.",
                OpenXrEye, failureReason);
            nativeRecoveryPending = true;
            return false;
        }
        if (stereoPairTaa && !Graphics.TaaResolvedThisFrame)
        {
            // This eye already rasterized with jitter. Do not mix it with a
            // reconstructed eye or replay/advance the world again.
            stereoPairTaaDeclined = eyeSceneComposed;
            return false;
        }
        if (stereoPairTaa && stereoHistoryReusable && !Graphics.TaaReadHistoryThisFrame)
            return false; // A cut discovered after Begin: restart both at phase zero.

        return true;
    }

    private void FinishStereoTemporalPair(bool submitted)
    {
        if (submitted && stereoSelection.Selected == "off") nativeRecoveryPending = false;
        stereoSubmittedTaa = submitted ? stereoPairTaa : null;
        stereoSubmittedMotionValid = submitted && stereoRenderedEyes == 2 && stereoPairMotionValid;
        bool reusable = submitted && StereoTemporalActive && stereoRenderedEyes == 2 &&
            currentStereoPair?.ResetRevision == Temporal.StereoResetRevision;
        if (Graphics.StereoTrial is { } trial && currentStereoPair != null)
            ReportTrialPair(trial, submitted, reusable);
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
