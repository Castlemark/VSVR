using Vintagestory.Client;
using Vintagestory.Client.NoObf;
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
    private readonly record struct StereoPlan(StereoUpscalerPair? Provider, string? SimulatedQuality,
        bool Taa, bool Reuse, float Delta)
    {
        internal bool Temporal => Taa || Provider != null;
        internal bool Reconstruct => Provider != null || SimulatedQuality != null;
        internal int Phases => Provider?.Phases ?? 8;
    }
    private StereoPlan stereoPlan;
    private bool StereoTemporalActive => stereoPlan.Temporal;
    private bool stereoHistoryReusable => stereoPlan.Reuse;
    private bool stereoPairTaaDeclined;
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

    private void SelectStereoUpscaler(RendererSettingsState settings, StereoUpscalerPair? provider, string? simulatedQuality)
    {
        var desktop = settings.Settings;
        if (provider != null)
        {
            stereoSelection = new(desktop.Upscaler, desktop.UpscalerQuality, provider.Provider, null);
            return;
        }
        // Device availability is diagnostic only. No provider has passed stereo
        // validation; retain the renderer's native gate without planning a desktop context.
        string? unavailable = ProbeStereoProviderUnavailable ? "simulated provider unavailable" :
            desktop.Upscaler == "off" ? null : upscalers!.Unavailable(desktop.Upscaler);
        string selected = simulatedQuality != null ? "simulated" : "off";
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
        awaitingInitialMotion = false;
        BeginStereoTemporalCapture(xr, client);
        var settings = services.RendererSettings;
        var provider = Graphics.StereoUpscaler;
        string? simulatedQuality = provider == null ? Graphics.StereoReconstructionQuality : null;
        SelectStereoUpscaler(settings, provider, simulatedQuality);
        stereoPairMotionValid = true;
        stereoPairTaaDeclined = false;
        var camera = client.MainCamera;
        currentStereoPair = new(xr, xr.SessionGeneration, client, client.EntityPlayer?.Pos.Dimension ?? 0,
            camera.ZNear, camera.ZFar, camera.Fov, EyeProjection.Read(xr, 0), EyeProjection.Read(xr, 1),
            Temporal.StereoResetRevision, stereoSelection.Selected, provider?.Quality ?? simulatedQuality);
        bool taaRequested = provider == null && settings.EffectiveTaa &&
            platform.DoPostProcessingEffects && GameFramebufferBindings.OffscreenEnabled(platform);
        if (!taaRequested || stereoTaaRetryPair?.Compatible(currentStereoPair) != true)
            ClearStereoTaaBackoff();
        bool waitingToRetry = stereoTaaSpatialPairsRemaining > 0;
        if (waitingToRetry) stereoTaaSpatialPairsRemaining--;
        bool taa = taaRequested && !waitingToRetry &&
            !ProbeDeniesStereoTaaPreparation && Graphics.PrepareStereoTaa();
        bool reuse = (provider != null || taa) && submittedStereoHistory?.Compatible(currentStereoPair) == true;
        stereoPlan = new(provider, simulatedQuality, taa, reuse, delta);
        if (reuse) stereoPhase = (stereoPhase + 1) % stereoPlan.Phases;
        else
        {
            stereoPhase = 0;
            Graphics.ResetStereoTaaHistory();
            if (StereoTemporalActive) Temporal.ResetStereoHistory(EnumTemporalResetReason.CameraHistoryLost);
        }
    }

    private void BeginStereoEye(int eye)
    {
        Temporal.SelectStereoEye(eye, stereoPlan.Temporal, stereoPhase, stereoPlan.Delta, stereoPlan.Phases);
        if (stereoPlan.Provider != null) Graphics.ResetFsr3InputPublication();
        Graphics.SelectStereoTaaEye(eye);
        Graphics.SceneNoHudCaptured = Graphics.UpscaledThisFrame = Graphics.UpscaledCompositeReady = false;
        Graphics.TaaResolvedThisFrame = Graphics.GodRaysInScene = false;
    }

    private void ReconstructStereoEye()
    {
        if (OpenXrEye < 0 || currentStereoPair == null) return;
        if (stereoPlan.Provider is { } provider) DispatchStereoUpscaler(provider);
        else if (stereoPlan.Taa && !ProbeDeclinesStereoTaaResolve())
            Graphics.RenderTaaResolve(Temporal, StereoTemporalProbeActive, ProbeRejectsStereoUpscalerEye());
    }

    private bool AcceptStereoEyeReconstruction()
    {
        var provider = stereoPlan.Provider;
        string? error = provider?.Failure;
        if (stereoPlan.Reconstruct)
        {
            if (!StereoTemporalActive) error ??= "resolve unavailable";
            if (!Graphics.UpscaledThisFrame)
                error ??= failureReason ?? (provider == null ? Graphics.TaaReadiness : "incomplete SDK dispatch");
            if (!Graphics.UpscaledCompositeReady) error ??= "composite unavailable";
        }
        if (stereoPlan.Taa && !Graphics.TaaResolvedThisFrame)
        {
            stereoPairTaaDeclined = !stereoPlan.Reconstruct && eyeSceneComposed;
            error ??= Graphics.TaaReadiness;
        }
        if (stereoPlan.Taa && stereoPlan.Reuse && !Graphics.TaaReadHistoryThisFrame)
            error ??= "history interrupted";
        if (StereoTemporalActive && currentStereoPair?.ResetRevision != Temporal.StereoResetRevision)
            error ??= "late history reset";
        if (error == null) return true;

        // Never replay a jittered eye. Withhold both and recover between frames.
        failedEye = OpenXrEye;
        failedWidth = PrimaryTarget?.Width;
        failedHeight = PrimaryTarget?.Height;
        failureReason = error;
        if (provider != null)
        {
            // Allow bounded first-eye motion pipeline warmup, never retry SDK failures.
            if (!awaitingInitialMotion || providerPairs > 0 || OpenXrEye == 1 || ++providerWarmupFailures >= 8)
                provider.Failure ??= error;
        }
        else if (stereoPlan.Reconstruct) nativeRecoveryPending = true;
        if (stereoPlan.Reconstruct)
            platform.Logger.Warning("VulkanStory: stereo {0} rejected eye {1}: {2}; withholding pair.",
                stereoSelection.Selected, failedEye, error);
        return false;
    }

    private void FinishStereoTemporalPair(bool submitted)
    {
        bool complete = submitted && currentStereoPair != null && stereoRenderedEyes == 2;
        if (complete && !stereoPlan.Reconstruct) nativeRecoveryPending = false;
        stereoSubmittedTaa = complete ? stereoPlan.Taa : null;
        stereoSubmittedMotionValid = complete && stereoPairMotionValid;
        bool reusable = complete && StereoTemporalActive &&
            currentStereoPair?.ResetRevision == Temporal.StereoResetRevision;
        if (stereoPlan.Provider is { } provider && currentStereoPair != null)
        {
            if (complete)
            {
                providerWarmupFailures = 0;
                providerPairs++;
            }
            ReportProviderPair(provider, complete, reusable);
        }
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
