using System.Numerics;
using Vintagestory.API.MathTools;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game.Input;

internal sealed partial class VrLocomotion
{
    private Vector2? leftHeading, rightHeading, bodyHeading;
    private float glanceSeconds;

    internal readonly record struct Orientation(Quaternion AnchorToBody, Quaternion LocalToAnchor)
    {
        internal Quaternion LocalToBody => Quaternion.Concatenate(LocalToAnchor, AnchorToBody);
        // Stock WalkVector faces +Z at yaw zero; XR forward is -Z.
        internal Quaternion AnchorToWorld(float yaw) =>
            Quaternion.Concatenate(AnchorToBody, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw - MathF.PI));
        internal Quaternion LocalToWorld(float yaw) =>
            Quaternion.Normalize(Quaternion.Concatenate(LocalToAnchor, AnchorToWorld(yaw)));

        internal static Quaternion Reference(Quaternion head)
        {
            var forward = Vector3.Transform(-Vector3.UnitZ, head);
            var right = Vector3.Transform(Vector3.UnitX, head);
            float yaw = forward.X * forward.X + forward.Z * forward.Z < .0001f
                ? MathF.Atan2(-right.Z, right.X) : MathF.Atan2(-forward.X, -forward.Z);
            return Quaternion.CreateFromAxisAngle(Vector3.UnitY, -yaw);
        }
    }

    private void ResetFacing()
    {
        leftHeading = rightHeading = bodyHeading = null;
        glanceSeconds = 0;
    }

    internal readonly record struct MovementOrientation(Vector2 Forward, float BodyAngle, Vector2? Pitch)
    {
        internal float BodyYaw(float yaw) => GameMath.Mod(yaw - BodyAngle, MathF.Tau);

        // Stock pitch is PI at the horizon, decreasing when looking up.
        internal float? GlidePitch => Pitch is { } p ? MathF.PI - MathF.Atan2(p.Y, p.X) : null;
    }

    internal MovementOrientation Movement(bool playerFacing, bool left, XrRuntime.TrackedPose head)
    {
        var facing = bodyHeading ?? Vector2.UnitY;
        var forward = (playerFacing ? null : left ? leftHeading : rightHeading) ?? facing;
        Vector2? pitch = null;
        if (head is { OrientationTracked: true, Orientation: { } rotation })
        {
            var gaze = Vector3.Transform(-Vector3.UnitZ, rotation);
            pitch = new Vector2(MathF.Sqrt(gaze.X * gaze.X + gaze.Z * gaze.Z), gaze.Y);
        }
        return new(forward, MathF.Atan2(facing.X, facing.Y), pitch);
    }

    internal void UpdateFacing(GameInputBridge.InputFrame prior, GameInputBridge.InputFrame frame, Quaternion basis)
    {
        var previous = prior.Tracking;
        var sample = frame.Tracking;
        if (previous.SessionGeneration != sample.SessionGeneration || previous.LocalSpace != sample.LocalSpace ||
            previous.InputRevision != sample.InputRevision || !sample.Focused || prior.Owner.Owner != frame.Owner.Owner)
            ResetFacing();
        if (previous.Left.Profile != sample.Left.Profile) leftHeading = null;
        if (previous.Right.Profile != sample.Right.Profile) rightHeading = null;
        if (frame.Owner.Context != GameInputBridge.InputContext.Gameplay) return;
        leftHeading = Heading(sample.Left.Aim, basis) ?? leftHeading;
        rightHeading = Heading(sample.Right.Aim, basis) ?? rightHeading;
        if (Heading(sample.Head, basis) is not { } gaze) return;
        bodyHeading ??= gaze;
        var current = bodyHeading.Value;
        if (Vector2.Dot(current, gaze) > .995f)
        {
            glanceSeconds = 0;
            return;
        }
        // A matching hand span lets the body follow a real turn before the glance timeout.
        bool turning = false;
        if (sample.Left.Grip is { PositionTracked: true, Position: { } left } &&
            sample.Right.Grip is { PositionTracked: true, Position: { } right })
        {
            var span = Vector3.Transform(right - left, basis);
            var torso = new Vector2(span.Z, span.X);
            if (torso.LengthSquared() > .04f)
            {
                torso = Vector2.Normalize(torso);
                turning = Vector2.Dot(torso, gaze) > .9f && Vector2.Dot(torso, current) < .98f;
            }
        }
        glanceSeconds += seconds;
        if (!turning && glanceSeconds < .45f) return;
        float angle = MathF.Atan2(current.Y * gaze.X - current.X * gaze.Y, Vector2.Dot(current, gaze));
        bodyHeading = Vector2.Transform(current, Matrix3x2.CreateRotation(-angle * (1 - MathF.Exp(-seconds * 14))));
    }

    private static Vector2? Heading(XrRuntime.TrackedPose pose, Quaternion basis)
    {
        if (!pose.OrientationTracked || pose.Orientation is not { } orientation) return null;
        var forward = Vector3.Transform(-Vector3.UnitZ, Quaternion.Concatenate(orientation, basis));
        var horizontal = new Vector2(forward.X, -forward.Z);
        return horizontal.LengthSquared() > .04f ? Vector2.Normalize(horizontal) : null;
    }
}
