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
    private float trackedHeight, borderPhase;
    private HeightBlend artificialHeight;
    private float StandingHeight => float.IsFinite(standing) ? standing : initialHeight ?? trackedHeight;

    private float Approach(float value, bool on, float duration) =>
        Math.Clamp(value + (on ? seconds : -seconds) / duration, 0, 1);
    private static float SmoothStep(float t) => t * t * (3 - 2 * t);
    private float low, high, stableSeconds = -1;
    private bool crouching;
    internal bool PhysicalCrouch { get; private set; }

    private bool ObservePosture(uint session, float? height, RendererSettings settings, float elapsed)
    {
        PhysicalCrouch = false;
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
        PhysicalCrouch = crouching;
        return PhysicalCrouch;
    }

    private void ResetPosture()
    {
        entryHeight = null;
        artificialHeight = default;
        borderPhase = 0;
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
        return trackedHeight + artificialHeight.Advance(standingEye - StandingHeight, target, seconds);
    }

    private struct HeightBlend
    {
        private float from, value, progress;
        private float? destination;

        internal float Advance(float initial, float target, float elapsed)
        {
            const float tolerance = .00001f;
            if (destination is not float previous || MathF.Abs(previous - target) > tolerance)
            {
                // Reverse along the current curve if the player releases mid-transition.
                bool reverse = destination.HasValue && MathF.Abs(from - target) <= tolerance;
                from = reverse ? destination.GetValueOrDefault() : destination.HasValue ? value : initial;
                progress = reverse ? 1 - progress : 0;
                destination = target;
            }
            progress = Math.Clamp(progress + elapsed / PostureSeconds, 0, 1);
            value = progress == 1 ? target : from + (target - from) * SmoothStep(progress);
            return value;
        }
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
