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
        int Dimension, float Near, float Far, float Fov, EyeProjection Left, EyeProjection Right, uint ResetRevision)
    {
        internal bool Compatible(StereoContinuity other) => ReferenceEquals(Runtime, other.Runtime) &&
            Session == other.Session && ReferenceEquals(Client, other.Client) && Dimension == other.Dimension &&
            Near == other.Near && Far == other.Far && Fov == other.Fov && ResetRevision == other.ResetRevision &&
            Left.Compatible(other.Left) && Right.Compatible(other.Right);
    }

    private StereoContinuity? submittedStereoHistory, currentStereoPair, stereoTaaDeclinedPair;
    private int stereoPhase, stereoRenderedEyes;
    private float stereoPairDelta;
    private bool stereoPairTaa, stereoHistoryReusable;
    private bool? stereoSubmittedTaa;

    private void BeginStereoTemporalPair(XrRuntime xr, ClientMain client, float delta)
    {
        BeginStereoTemporalCapture(xr);
        var camera = client.MainCamera;
        currentStereoPair = new(xr, xr.SessionGeneration, client, client.EntityPlayer?.Pos.Dimension ?? 0,
            camera.ZNear, camera.ZFar, camera.Fov, EyeProjection.Read(xr, 0), EyeProjection.Read(xr, 1),
            Temporal.StereoResetRevision);
        bool taaRequested = services.RendererSettings.EffectiveTaa &&
            platform.DoPostProcessingEffects && GameFramebufferBindings.OffscreenEnabled(platform);
        // A post-raster decline cannot be retried spatially in this frame. Stay
        // spatial until configuration or continuity changes, not just for one pair.
        if (!taaRequested || stereoTaaDeclinedPair?.Compatible(currentStereoPair) != true)
            stereoTaaDeclinedPair = null;
        stereoPairTaa = taaRequested && stereoTaaDeclinedPair == null &&
            !ProbeDeniesStereoTaaPreparation && Graphics.PrepareStereoTaa();
        if (!stereoPairTaa) Graphics.ReleaseStereoTaaSampleTargets();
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
        if (stereoPairTaa && !Graphics.TaaResolvedThisFrame)
        {
            // This eye already rasterized with jitter. Do not mix it with a
            // reconstructed eye or replay/advance the world again.
            if (eyeSceneComposed) stereoTaaDeclinedPair = currentStereoPair;
            return false;
        }
        if (stereoPairTaa && stereoHistoryReusable && !Graphics.TaaReadHistoryThisFrame)
            return false; // A cut discovered after Begin: restart both at phase zero.

        return !ProbeRejectsStereoUpscalerEye();
    }

    private void FinishStereoTemporalPair(bool submitted)
    {
        stereoSubmittedTaa = submitted ? stereoPairTaa : null;
        bool reusable = submitted && stereoPairTaa && stereoRenderedEyes == 2 &&
            currentStereoPair?.ResetRevision == Temporal.StereoResetRevision;
        submittedStereoHistory = reusable ? currentStereoPair : null;
        if (!reusable) Graphics.ResetStereoTaaHistory();
        if (currentStereoPair != null) CaptureStereoTemporalOutcome(submitted, reusable);
        if (stereoTaaDeclinedPair != null) Graphics.ReleaseStereoTaaSampleTargets();
        currentStereoPair = null;
        stereoRenderedEyes = 0;
    }
}
