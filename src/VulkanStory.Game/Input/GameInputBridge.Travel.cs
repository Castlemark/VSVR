using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    private readonly Dictionary<string, HeldKey> travelKeys = new();
    internal Vector2 TravelAxes { get; private set; }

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
        foreach (var key in travelKeys.Values) InjectControllerKey(key.Event(), false);
        travelKeys.Clear();
    }

    private void DispatchTravel(bool playerFacing, bool crouching)
    {
        if (GameplayClient == null)
        {
            StopTravel();
            return;
        }

        var forward = Locomotion.Forward(playerFacing, resolver.MovementSource.IsLeft());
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
        }
        if (!down || mapping.Code is < 0 or >= 240) return;
        travelKeys[action] = mapping;
        InjectControllerKey(mapping.Event(), true);
    }

}
