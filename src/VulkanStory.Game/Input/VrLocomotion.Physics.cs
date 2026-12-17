using System.Numerics;
using Vintagestory.API.Common.Entities;

namespace VulkanStory.Game.Input;

internal sealed partial class VrLocomotion
{
    private Vector3 pendingTurn;

    private void DiscardPendingBodyDisplacement() => pendingTurn = default;

    private void ObserveTurn(float turnYaw)
    {
        if (turnYaw == 0) return;
        // EyeOffset already uses the new yaw. Move the feet by the opposite
        // chord, using this sample's head rather than the estimated neck pivot.
        // Include it in the view until physics consumes it, even at >60 Hz.
        var undo = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -turnYaw);
        pendingTurn += Vector3.Transform(EyeOffset, undo) - EyeOffset;
    }

    internal readonly record struct Request(Vector3 Turn, Vector3 Physical)
    {
        internal Vector3 Total => Turn + Physical;
    }

    internal Request RequestTravel(EntityPos position, bool climbingNow)
    {
        if (!ReferenceEquals(position, body)) return default;
        var physical = BeginTick(climbingNow);
        var request = new Request(pendingTurn, physical);
        pendingTurn = default;
        if (request.Total == Vector3.Zero && request.Turn != Vector3.Zero)
            AcceptBodyTravel(default, request);
        return request;
    }

    internal void CompleteTravel(Request request, double x, double z)
    {
        var total = request.Total;
        AcceptBodyTravel(new(Accepted(x, total.X), 0, Accepted(z, total.Z)), request);
        static float Accepted(double actual, float requested) =>
            (float)Math.Clamp(actual, Math.Min(0, requested), Math.Max(0, requested));
    }

    private void AcceptBodyTravel(Vector3 accepted, Request request)
    {
        var (turn, physical) = request;
        // A blocked chord is lost, not retried. Only physical steps change
        // the tracking origins. Attribute any remaining travel to those steps.
        var step = Vector3.Clamp(accepted - turn, Vector3.Min(physical, Vector3.Zero),
            Vector3.Max(physical, Vector3.Zero));
        ShiftTrackingOrigin(step);
        lastTravel = accepted;
    }
}
