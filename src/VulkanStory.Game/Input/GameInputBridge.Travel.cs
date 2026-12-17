using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    private readonly Dictionary<string, HeldKey> travelKeys = new();
    internal Vector2 TravelAxes { get; private set; }
    internal EntityControls? PitchControls { get; set; }
    private Vector2 travelForward;

    private Vector2? HeadPitch
    {
        get
        {
            if (Frame.Tracking.Head is not { OrientationTracked: true, Orientation: { } head }) return null;
            var gaze = Vector3.Transform(-Vector3.UnitZ, head);
            return new Vector2(MathF.Sqrt(gaze.X * gaze.X + gaze.Z * gaze.Z), gaze.Y);
        }
    }

    // Stock pitch is PI at the horizon, decreasing when looking up.
    internal float? GlidePitch => HeadPitch is { } pitch ? MathF.PI - MathF.Atan2(pitch.Y, pitch.X) : null;

    internal void ApplyTravelPitch(EntityControls controls, float yaw)
    {
        if (!ReferenceEquals(controls, PitchControls) || TravelAxes == default ||
            HeadPitch is not { } pitch || controls.FlyPlaneLock == EnumFreeMovAxisLock.Y) return;

        // Swimming and flight both consume FlyVector. Tilt forward travel, not strafing.
        var forward = Vector2.Transform(travelForward, Matrix3x2.CreateRotation(-yaw));
        var walk = controls.WalkVector;
        double along = walk.X * forward.X + walk.Z * forward.Y;
        double offset = along * (pitch.X - 1);
        controls.FlyVector.Set(controls.FlyPlaneLock == EnumFreeMovAxisLock.X ? 0 : walk.X + offset * forward.X,
            along * pitch.Y, controls.FlyPlaneLock == EnumFreeMovAxisLock.Z ? 0 : walk.Z + offset * forward.Y);
    }

    internal void ApplyPlayerFacing(EntityPlayer player)
    {
        if (GameplayClient is not { } client || !ReferenceEquals(client.EntityPlayer, player)) return;
        // Snap yaw is already in the camera basis. Add physical facing only to the avatar.
        player.BodyYaw = Locomotion.BodyYaw(client.mouseYaw);
    }

    internal void ReleaseTravel()
    {
        resolver.Interrupt();
        Locomotion.Interrupt();
        StopTravel();
    }

    private void StopTravel()
    {
        TravelAxes = default;
        PitchControls = null;
        foreach (var key in travelKeys.Values) InjectControllerKey(key.Event(), false);
        travelKeys.Clear();
        lastControllerRelease = null;
    }

    private void DispatchTravel(bool playerFacing, bool crouching)
    {
        if (GameplayClient == null)
        {
            StopTravel();
            return;
        }

        var forward = Locomotion.Forward(playerFacing, resolver.MovementSource.IsLeft());
        travelForward = forward;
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
        TravelKey(VrCommands.Sprint.Hotkey!, GlKeys.LControl, resolver.SprintDown);
        TravelKey(VrCommands.Sneak.Hotkey!, GlKeys.LShift, Actions.Sneak.Active || crouching);
    }

    private void TravelKey(string action, GlKeys fallback, bool down)
    {
        var mapping = down ? HeldKey.Resolve(action, fallback) : default;
        if (travelKeys.TryGetValue(action, out var held))
        {
            if (down && held == mapping) return;
            travelKeys.Remove(action);
            InjectControllerKey(held.Event(), false);
            // A cancelled or remapped hold isn't the first tap of a shortcut.
            if (resolver.BindingsChanged || down) lastControllerRelease = null;
        }
        if (!down || mapping.Code is < 0 or >= 240) return;
        travelKeys[action] = mapping;
        InjectControllerKey(mapping.Event(), true);
    }

}
