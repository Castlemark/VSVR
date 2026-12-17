using Vintagestory.API.Common;

namespace VulkanStory.Game.Input;

internal sealed partial class VrLocomotion
{
    // EntityPlayer.updateEyeHeight in the supported game version.
    private const float SneakHeightRatio = .8f;
    private uint heightSession;
    private float standing = float.NegativeInfinity;
    private const float BorderInSeconds = .1f, BorderOutSeconds = .15f, RecoverySeconds = .2f, PostureSeconds = .125f;
    private float? initialHeight, entryHeight;
    private float trackedHeight, heightOffset, fromOffset, transition, borderPhase;
    private float? targetOffset;
    private float StandingHeight => float.IsFinite(standing) ? standing : initialHeight ?? trackedHeight;

    private float Approach(float value, bool on, float duration) =>
        Math.Clamp(value + (on ? seconds : -seconds) / duration, 0, 1);
    private static float SmoothStep(float t) => t * t * (3 - 2 * t);
    private float low, high, stableSeconds = -1;
    private bool crouching;

    private bool ObservePosture(uint session, float? height, RendererSettings settings, float elapsed)
    {
        if (heightSession != session)
        {
            heightSession = session;
            standing = float.NegativeInfinity;
            initialHeight = null;
            trackedHeight = 0;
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
        trackedHeight = current;
        if (!float.IsFinite(standing)) return false;
        float dropMetres = standing - current;
        if (dropMetres * 100 >= settings.VrSneakEnterCm) crouching = true;
        else if (dropMetres * 100 <= settings.VrSneakReleaseCm) crouching = false;
        return crouching;
    }

    private void ResetPosture()
    {
        entryHeight = null;
        targetOffset = null;
        heightOffset = fromOffset = transition = borderPhase = 0;
    }

    private double ApplyPosture(EntityPlayer player)
    {
        var controls = player.Controls;
        float standingEye = (float)player.Properties.EyeHeight;
        bool lowered = controls.Sneak && !controls.IsClimbing && !controls.IsFlying && !controls.FloorSitting;
        borderPhase = Approach(borderPhase, controls.Sneak, controls.Sneak ? BorderInSeconds : BorderOutSeconds);
        if (!initialHeight.HasValue) return lowered ? standingEye * SneakHeightRatio : standingEye;
        entryHeight = lowered ? entryHeight ?? trackedHeight : null;
        float target = entryHeight is float entry ? standingEye * SneakHeightRatio - entry : standingEye - StandingHeight;
        if (targetOffset is float previous && target != previous && target == fromOffset)
        {
            // Retrace the same curve on reversal rather than restarting a full blend.
            fromOffset = previous;
            targetOffset = target;
            transition = 1 - transition;
        }
        else if (targetOffset != target)
        {
            fromOffset = targetOffset == null ? standingEye - StandingHeight : heightOffset;
            targetOffset = target;
            transition = 0;
        }
        // Ease only the artificial offset. Physical height is never filtered.
        transition = Approach(transition, true, PostureSeconds);
        heightOffset = transition == 1 ? target : fromOffset + (target - fromOffset) * SmoothStep(transition);
        return trackedHeight + heightOffset;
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
