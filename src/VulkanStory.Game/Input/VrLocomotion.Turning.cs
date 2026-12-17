using System.Numerics;

namespace VulkanStory.Game.Input;

internal sealed partial class VrLocomotion
{
    private float currentSnap, queuedSnap, snapSeconds;
    private bool snapConsumed;

    private const float SnapAngle = MathF.PI / 4, SnapSeconds = .1f;
    internal void CancelTurnAnimation()
    {
        currentSnap = queuedSnap = snapSeconds = 0;
        snapConsumed = false;
    }

    private float AdvanceTurn(GameInputBridge.TrackedAction<Vector2> turn, float elapsed)
    {
        if (turn.Value is not { } stick || turn.Phase == GameInputBridge.ActionPhase.Cancelled)
        {
            CancelTurnAnimation();
            return 0;
        }

        // Advance only turns known at the start of this interval.
        float yaw = 0;
        while (elapsed > 0 && currentSnap != 0)
        {
            float before = snapSeconds;
            snapSeconds = MathF.Min(SnapSeconds, before + elapsed);
            yaw += currentSnap * (Progress(snapSeconds) - Progress(before));
            if (snapSeconds < SnapSeconds) break;
            elapsed -= SnapSeconds - before;
            currentSnap = queuedSnap;
            queuedSnap = snapSeconds = 0;
        }

        // The resolver releases only at radial center. A vertical push can
        // become a turn, but sweeping straight across cannot trigger twice.
        if (!turn.Active) snapConsumed = false;
        else if (!snapConsumed && MathF.Abs(stick.X) >= .6f)
        {
            snapConsumed = true;
            float angle = -MathF.CopySign(SnapAngle, stick.X);
            if (currentSnap == 0) currentSnap = angle;
            else if (queuedSnap == 0) queuedSnap = angle;
        }
        return yaw;
    }

    private static float Progress(float elapsed)
    {
        float t = elapsed / SnapSeconds;
        return t + .25f * (SmoothStep(t) - t);
    }
}
