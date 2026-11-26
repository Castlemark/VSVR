namespace VulkanStory.Game;

internal sealed class VrStockControlMotion
{
    private object? toggle;
    private float pitch;
    private readonly VrSliderMotion scroll = new();

    internal float Scrollbar(object? gesture, int? y, float seconds) => scroll.Sample(gesture, y, seconds);

    internal float Switch(object? control, bool pressed, bool on, float seconds)
    {
        if (!ReferenceEquals(control, toggle))
        {
            toggle = control;
            pitch = 0;
        }

        float target = control != null && pressed ? (on ? .13f : -.13f) : 0;
        float step = float.IsFinite(seconds) ? Math.Clamp(seconds, 0, .1f) * 6 : 0;
        return pitch += Math.Clamp(target - pitch, -step, step);
    }
}
