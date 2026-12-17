using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    private readonly Dictionary<string, HeldKey> travelKeys = new();
    private Vector2? leftHeading, rightHeading, bodyHeading;
    private float glanceSeconds;
    internal Vector2 TravelAxes { get; private set; }
    internal bool OwnsLocomotion(ClientMain client) => LocomotionClient == client;
    internal void ApplyPlayerFacing(EntityPlayer player)
    {
        if (LocomotionClient is not { } client || !ReferenceEquals(client.EntityPlayer, player)) return;
        // Snap yaw is already in the camera basis. Add physical facing only to the avatar.
        var facing = bodyHeading ?? Vector2.UnitY;
        player.BodyYaw = Vintagestory.API.MathTools.GameMath.Mod(
            client.mouseYaw - MathF.Atan2(facing.X, facing.Y), MathF.Tau);
    }

    private ClientMain? LocomotionClient => Frame.Owner.Context == InputContext.Gameplay &&
        Frame.Owner.Owner is ClientMain { IsSingleplayer: true, IsPaused: false,
            EntityPlayer: { Alive: true, MountedOn: null }, MainCamera.UpdateCameraPos: true } client
        ? client : null;

    internal void ReleaseTravel()
    {
        resolver.Interrupt();
        CancelSnapTurn();
        leftHeading = rightHeading = bodyHeading = null;
        glanceSeconds = 0;
        StopTravel();
    }

    private void StopTravel()
    {
        TravelAxes = default;
        foreach (var key in travelKeys.Values) InjectControllerKey(key.Event(), false);
        travelKeys.Clear();
    }

    private void DispatchTravel(InputFrame prior, Quaternion? basis, bool playerFacing, float? elapsed)
    {
        var previous = prior.Tracking;
        var sample = Frame.Tracking;
        if (previous.SessionGeneration != sample.SessionGeneration || previous.LocalSpace != sample.LocalSpace ||
            previous.InputRevision != sample.InputRevision || !sample.Focused || prior.Owner.Owner != Frame.Owner.Owner)
        {
            leftHeading = rightHeading = bodyHeading = null;
            glanceSeconds = 0;
        }
        if (previous.Left.Profile != sample.Left.Profile) leftHeading = null;
        if (previous.Right.Profile != sample.Right.Profile) rightHeading = null;
        if (LocomotionClient == null || basis is not { } localToBody)
        {
            StopTravel();
            return;
        }

        leftHeading = Heading(sample.Left.Aim, localToBody) ?? leftHeading;
        rightHeading = Heading(sample.Right.Aim, localToBody) ?? rightHeading;
        UpdateBodyHeading(sample, localToBody, elapsed);
        Vector2? controller = resolver.MovementSource.IsLeft() ? leftHeading : rightHeading;
        var forward = (playerFacing ? bodyHeading : controller ?? bodyHeading) ?? Vector2.UnitY;
        var stick = Actions.Movement.Active ? Actions.Movement.Value.GetValueOrDefault() : default;
        var travel = forward * stick.Y + new Vector2(forward.Y, -forward.X) * stick.X;
        // SDL and the negotiated analog protocol use negative Y for forward, OpenXR uses positive Y.
        TravelAxes = new(travel.X, -travel.Y);
        float threshold = travel.Length() * .38268343f; // nearest of eight stock walk directions
        TravelKey("walkforward", GlKeys.W, travel.Y > threshold);
        TravelKey("walkbackward", GlKeys.S, -travel.Y > threshold);
        TravelKey("walkleft", GlKeys.A, -travel.X > threshold);
        TravelKey("walkright", GlKeys.D, travel.X > threshold);
        TravelKey(VrCommands.Jump.Hotkey!, GlKeys.Space, Actions.Jump.Active);
        TravelKey(VrCommands.Sprint.Hotkey!, GlKeys.LControl, Actions.Sprint.Active);
    }

    private void TravelKey(string action, GlKeys fallback, bool down)
    {
        var mapping = down ? HeldKey.Resolve(action, fallback) : default;
        if (travelKeys.TryGetValue(action, out var held))
        {
            if (down && held == mapping) return;
            travelKeys.Remove(action);
            InjectControllerKey(held.Event(), false);
        }
        if (!down || mapping.Code is < 0 or >= 240) return;
        travelKeys[action] = mapping;
        InjectControllerKey(mapping.Event(), true);
    }

    private static Vector2? Heading(XrRuntime.TrackedPose pose, Quaternion localToBody)
    {
        if (!pose.OrientationTracked || pose.Orientation is not { } orientation) return null;
        var forward = Vector3.Transform(-Vector3.UnitZ, Quaternion.Concatenate(orientation, localToBody));
        var horizontal = new Vector2(forward.X, -forward.Z);
        return horizontal.LengthSquared() > .04f ? Vector2.Normalize(horizontal) : null;
    }

    private void UpdateBodyHeading(XrRuntime.TrackingFrame sample, Quaternion localToBody, float? elapsed)
    {
        if (Heading(sample.Head, localToBody) is not { } gaze) return;
        bodyHeading ??= gaze;
        var current = bodyHeading.Value;
        float dt = elapsed is > 0 and < .25f ? elapsed.Value : 0;
        // A turn of both hands with the head corroborates a body turn. Pointing one
        // controller elsewhere must not steer Player Facing.
        bool turning = false;
        if (sample.Left.Grip is { PositionTracked: true, Position: { } left } &&
            sample.Right.Grip is { PositionTracked: true, Position: { } right })
        {
            var span = Vector3.Transform(right - left, localToBody);
            var torso = new Vector2(span.Z, span.X);
            if (torso.LengthSquared() > .04f)
            {
                torso = Vector2.Normalize(torso);
                turning = Vector2.Dot(torso, gaze) > .9f && Vector2.Dot(torso, current) < .98f;
            }
        }
        if (Vector2.Dot(current, gaze) > .995f)
        {
            glanceSeconds = 0;
            return;
        }
        glanceSeconds += dt;
        if (!turning && glanceSeconds < .45f) return;
        float angle = MathF.Atan2(current.Y * gaze.X - current.X * gaze.Y, Vector2.Dot(current, gaze));
        bodyHeading = Vector2.Transform(current, Matrix3x2.CreateRotation(-angle * (1 - MathF.Exp(-dt * 14))));
    }
}
