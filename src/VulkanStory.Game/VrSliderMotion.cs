namespace VulkanStory.Game;

internal sealed class VrSliderMotion
{
    private object? gesture;
    private int? x;
    private float tilt;

    internal float Sample(object? held, int? pointerX, float seconds)
    {
        if (held == null || !ReferenceEquals(gesture, held))
        {
            gesture = held;
            x = pointerX;
            return tilt = 0;
        }

        int dx = x is { } previous && pointerX is { } next ? next - previous : 0;
        x = pointerX;
        if (dx != 0)
            return tilt = Math.Clamp(dx * .012f, -.16f, .16f);
        float decay = float.IsFinite(seconds) ? Math.Clamp(seconds, 0, .25f) * .8f : 0;
        float remaining = MathF.Abs(tilt) - decay;
        return tilt = remaining > .0001f ? MathF.CopySign(remaining, tilt) : 0;
    }
}
