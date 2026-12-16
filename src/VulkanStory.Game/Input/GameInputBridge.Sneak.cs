using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    private uint heightSession;
    private float standing = float.NegativeInfinity;
    private float low, high, stableSeconds = -1;
    private bool crouching;
    internal bool Sneaking { get; private set; }

    internal void DispatchSneak(XrRuntime xr, RendererSettings settings)
    {
        var sample = Frame.Tracking;
        if (heightSession != xr.SessionGeneration)
        {
            heightSession = xr.SessionGeneration;
            standing = float.NegativeInfinity;
            stableSeconds = -1;
            crouching = false;
        }

        bool tracked = sample.Focused && sample.Head.FullyTracked != null;
        if (tracked && sample.Head.Position is { } position)
        {
            // Use the continuous anchor, not the room-scale origin reset on world entry.
            float height = Vector3.Transform(position, xr.LocalToAnchorRotation).Y + xr.LocalToAnchorTranslation.Y;
            ObserveHeight(height, xr.FrameElapsedSeconds);
            float drop = (standing - height) * 100;
            if (drop >= settings.VrSneakEnterCm) crouching = true;
            else if (drop <= settings.VrSneakReleaseCm) crouching = false;
        }
        else stableSeconds = -1;

        // One held stock key, independent of the SDL gamepad's toggle preference.
        Sneaking = Frame.Owner.Context == InputContext.Gameplay &&
            Frame.Owner.Owner is ClientMain { IsSingleplayer: true, EntityPlayer: { Alive: true, MountedOn: null } } &&
            (Actions.Sneak.Active || (tracked && crouching));
        TravelKey(VrCommands.Sneak.Hotkey!, GlKeys.LShift, Sneaking);
    }

    private void ObserveHeight(float height, float? elapsed)
    {
        // Require half a second in a 4 cm band. A single high sample can
        // neither raise the estimate nor count time across a tracking gap.
        if (stableSeconds < 0 || elapsed is not (> 0 and < .2f) ||
            height > low + .04f || height < high - .04f)
        {
            low = high = height;
            stableSeconds = 0;
            return;
        }
        low = MathF.Min(low, height);
        high = MathF.Max(high, height);
        stableSeconds += elapsed.Value;
        if (stableSeconds < .5f) return;
        standing = MathF.Max(standing, low);
        stableSeconds = -1;
    }
}
