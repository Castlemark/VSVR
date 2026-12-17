using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    private readonly Dictionary<string, HeldKey> travelKeys = new();
    private Vector2 travelAxes;
    private EntityControls? pitchControls;
    private Ownership postureOwner;
    private VrLocomotion.MovementOrientation movementOrientation;

    internal Vector2 BindTravel(ClientMain client, EntityControls controls, bool physical)
    {
        var axes = OwnsGameplay(client) ? travelAxes : default;
        pitchControls = axes != default && !physical &&
            (client.player.WorldData.FreeMove || client.EntityPlayer.Swimming) ? controls : null;
        return axes;
    }

    internal float? GlidePitch => movementOrientation.GlidePitch;

    internal void ApplyTravelPitch(EntityControls controls, float yaw)
    {
        if (!ReferenceEquals(controls, pitchControls) || travelAxes == default || GameplayClient == null ||
            movementOrientation.Pitch is not { } pitch || controls.FlyPlaneLock == EnumFreeMovAxisLock.Y) return;

        // Swimming and flight both consume FlyVector. Tilt forward travel, not strafing.
        var forward = Vector2.Transform(movementOrientation.Forward, Matrix3x2.CreateRotation(-yaw));
        var walk = controls.WalkVector;
        double along = walk.X * forward.X + walk.Z * forward.Y;
        double offset = along * (pitch.X - 1);
        controls.FlyVector.Set(controls.FlyPlaneLock == EnumFreeMovAxisLock.X ? 0 : walk.X + offset * forward.X,
            along * pitch.Y, controls.FlyPlaneLock == EnumFreeMovAxisLock.Z ? 0 : walk.Z + offset * forward.Y);
    }

    internal void ApplyPlayerFacing(EntityPlayer player)
    {
        if (movementOrientation.Forward == default || GameplayClient is not { } client ||
            !ReferenceEquals(client.EntityPlayer, player)) return;
        // Snap yaw is already in the camera basis. Add physical facing only to the avatar.
        player.BodyYaw = movementOrientation.BodyYaw(client.mouseYaw);
    }

    internal void ReleaseTravel()
    {
        resolver.Interrupt();
        Locomotion.Interrupt();
        postureOwner = default;
        ClearTravel();
    }

    // A shortcut changed owners after sampling the head. Keep this sample across
    // the handoff, but never carry over the previous owner's button or stick.
    private void StopTravel()
    {
        ClearTravel();
        postureOwner = Locomotion.PhysicalCrouch
            ? CurrentOwner(Frame.Tracking, RuntimeControl.VrCapture.Read() != null) : default;
    }

    internal bool RequestsPhysicalSneak(ClientMain client)
    {
        if (!ReferenceEquals(postureOwner.Owner, client) || !EligibleForGameplay(client)) return false;
        if (postureOwner.Context == InputContext.Gameplay) return true;
        // Sneak is also descent in flight, water and on ladders.
        return postureOwner.ActiveWorldDialog && !client.player.WorldData.FreeMove &&
            !client.EntityPlayer.Controls.IsClimbing && !client.EntityPlayer.Swimming &&
            !client.EntityPlayer.IsEyesSubmerged();
    }

    private void ClearTravel()
    {
        Locomotion.CancelTurnAnimation();
        movementOrientation = default;
        travelAxes = default;
        pitchControls = null;
        foreach (var key in travelKeys.Values) InjectControllerKey(key.Event(), false);
        travelKeys.Clear();
        lastControllerRelease = null;
    }

    private void DispatchTravel(bool playerFacing, bool crouching)
    {
        postureOwner = crouching ? Frame.Owner : default;
        if (GameplayClient == null)
        {
            ClearTravel();
            return;
        }

        movementOrientation = Locomotion.Movement(playerFacing, resolver.MovementSource.IsLeft(), Frame.Tracking.Head);
        var forward = movementOrientation.Forward;
        var stick = Actions.Movement.Active ? Actions.Movement.Value.GetValueOrDefault() : default;
        var travel = forward * stick.Y + new Vector2(forward.Y, -forward.X) * stick.X;
        // SDL and the negotiated analog protocol use negative Y for forward, OpenXR uses positive Y.
        travelAxes = new(travel.X, -travel.Y);
        float threshold = travel.Length() * .38268343f; // nearest of eight stock walk directions
        TravelKey("walkforward", GlKeys.W, travel.Y > threshold);
        TravelKey("walkbackward", GlKeys.S, -travel.Y > threshold);
        TravelKey("walkleft", GlKeys.A, -travel.X > threshold);
        TravelKey("walkright", GlKeys.D, travel.X > threshold);
        TravelKey(VrCommands.Jump.Hotkey!, GlKeys.Space, Actions.Jump.Active);
        TravelKey(VrCommands.Sprint.Hotkey!, GlKeys.LControl, resolver.SprintDown);
        TravelKey(VrCommands.Sneak.Hotkey!, GlKeys.LShift, Actions.Sneak.Active);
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
        if (!down || !VrCommand.IsKeyboardKey(mapping.Code)) return;
        travelKeys[action] = mapping;
        InjectControllerKey(mapping.Event(), true);
    }

}
