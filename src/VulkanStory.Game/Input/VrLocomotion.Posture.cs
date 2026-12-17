using Vintagestory.API.Common;

namespace VulkanStory.Game.Input;

internal sealed partial class VrLocomotion
{
    // EntityPlayer.updateEyeHeight in the supported game version.
    private const float SneakHeightRatio = .8f;
    private uint heightSession;
    private float standing = float.NegativeInfinity;
    private float? initialHeight, entryDrop;
    private float dropMetres, heightOffset, fromOffset, transition, border;
    private float low, high, stableSeconds = -1;
    private bool crouching;

    private bool ObservePosture(uint session, float? height, RendererSettings settings, float elapsed)
    {
        if (heightSession != session)
        {
            heightSession = session;
            standing = float.NegativeInfinity;
            initialHeight = null;
            dropMetres = 0;
            stableSeconds = -1;
            crouching = false;
        }
        if (height is not { } current)
        {
            stableSeconds = -1;
            return false;
        }
        initialHeight ??= current;
        ObserveHeight(current, elapsed);
        dropMetres = (float.IsFinite(standing) ? standing : initialHeight.Value) - current;
        if (!float.IsFinite(standing)) return false;
        if (dropMetres * 100 >= settings.VrSneakEnterCm) crouching = true;
        else if (dropMetres * 100 <= settings.VrSneakReleaseCm) crouching = false;
        return crouching;
    }

    private void ResetPosture()
    {
        entryDrop = null;
        heightOffset = fromOffset = transition = border = 0;
    }

    private double ApplyPosture(EntityPlayer player, float seconds)
    {
        var controls = player.Controls;
        bool lowered = controls.Sneak && !controls.IsClimbing && !controls.IsFlying && !controls.FloorSitting;
        border = Math.Clamp(border + seconds / (controls.Sneak ? .1f : -.15f), 0, 1);
        if (lowered != entryDrop.HasValue)
        {
            entryDrop = lowered ? dropMetres : null;
            fromOffset = heightOffset;
            transition = 0;
        }
        // Ease only the artificial offset. Physical height is never filtered.
        float standingEye = (float)player.Properties.EyeHeight;
        float target = entryDrop is float drop ? drop - standingEye * (1 - SneakHeightRatio) : 0;
        transition = Math.Min(1, transition + seconds / .125f);
        float t = transition * transition * (3 - 2 * transition);
        heightOffset = fromOffset + (target - fromOffset) * t;
        return standingEye - dropMetres + heightOffset;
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
