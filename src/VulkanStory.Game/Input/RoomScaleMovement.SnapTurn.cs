using System.Numerics;
using Vintagestory.API.Common.Entities;

namespace VulkanStory.Game.Input;

internal sealed partial class RoomScaleMovement
{
    private float turnYaw;
    private Vector3 pendingTurn;

    internal void Turn(float yaw) => turnYaw += yaw;

    private void ResetTurn()
    {
        turnYaw = 0;
        pendingTurn = default;
    }

    private void ObserveTurn()
    {
        if (turnYaw == 0) return;
        // EyeOffset already uses the new yaw. Move the feet by the opposite
        // chord, using this sample's head rather than the estimated neck pivot.
        // Include it in the view until physics consumes it, even at >60 Hz.
        var undo = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -turnYaw);
        pendingTurn += Vector3.Transform(EyeOffset, undo) - EyeOffset;
        turnYaw = 0;
    }

    internal Vector3 ConsumeTurn(EntityPos position)
    {
        if (!ReferenceEquals(position, body)) return default;
        var turn = pendingTurn;
        pendingTurn = default;
        return turn;
    }

    internal void AcceptBodyTravel(Vector3 accepted, Vector3 turn, Vector3 physical)
    {
        // A blocked chord is lost, not retried. Only physical steps change
        // the tracking origins. Attribute any remaining travel to those steps.
        var step = Vector3.Clamp(accepted - turn, Vector3.Min(physical, Vector3.Zero),
            Vector3.Max(physical, Vector3.Zero));
        AcceptTravel(step);
        lastTravel = accepted;
    }
}
