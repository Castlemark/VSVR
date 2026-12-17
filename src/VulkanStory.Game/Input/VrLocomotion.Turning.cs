using System.Numerics;

namespace VulkanStory.Game.Input;

internal sealed partial class VrLocomotion
{
    private readonly Queue<float> snapTurns = new();
    private float snapSeconds;
    private bool snapConsumed;

    private const float SnapAngle = MathF.PI / 4, SnapSeconds = .1f;
    private void CancelTurnAnimation()
    {
        snapTurns.Clear();
        snapSeconds = 0;
        snapConsumed = false;
    }

    private float AdvanceTurn(GameInputBridge.TrackedAction<Vector2> turn, float? elapsed)
    {
        if (turn.Value is not { } stick || turn.Phase == GameInputBridge.ActionPhase.Cancelled)
        {
            CancelTurnAnimation();
            return 0;
        }

        // The resolver releases only at radial center. A vertical push can
        // become a turn, but sweeping straight across cannot trigger twice.
        if (!turn.Active) snapConsumed = false;
        else if (!snapConsumed && MathF.Abs(stick.X) >= .6f)
        {
            snapConsumed = true;
            bool starting = snapTurns.Count == 0;
            snapTurns.Enqueue(-MathF.CopySign(SnapAngle, stick.X));
            // Elapsed covers the interval before this deflection was sampled.
            if (starting) return 0;
        }

        float remaining = elapsed.GetValueOrDefault();
        float yaw = 0;
        while (remaining > 0 && snapTurns.TryPeek(out float angle))
        {
            float step = MathF.Min(remaining, SnapSeconds - snapSeconds);
            yaw += angle * (step / SnapSeconds);
            remaining -= step;
            snapSeconds += step;
            if (snapSeconds < SnapSeconds) break;
            snapTurns.Dequeue();
            snapSeconds = 0;
        }
        return yaw;
    }
}
