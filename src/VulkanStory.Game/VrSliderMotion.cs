using HarmonyLib;
using Vintagestory.API.Client;

namespace VulkanStory.Game;

internal sealed class VrSliderMotion
{
    private static readonly AccessTools.FieldRef<GuiElementSlider, double> Padding =
        AccessTools.FieldRefAccess<GuiElementSlider, double>("padding");
    private static readonly AccessTools.FieldRef<GuiElementSlider, double> HandleWidth =
        AccessTools.FieldRefAccess<GuiElementSlider, double>("handleWidth");
    private const float MaxPull = .32f;
    private float pull;

    internal static (float Min, float Max, float CenterOffset) Rail(GuiElementSlider slider)
    {
        double padding = Padding(slider), handle = HandleWidth(slider);
        double left = slider.Bounds.renderX + padding;
        return ((float)left, (float)(left + slider.Bounds.InnerWidth - 2 * padding - handle / 2),
            (float)((handle + 4) / 2 - padding));
    }

    internal float SamplePull(object? held, int? pointerX, float width, float overpull, float seconds)
    {
        if (!ReferenceEquals(gesture, held) && held != null) pull = 0;
        int dx = held != null && ReferenceEquals(gesture, held) && x is { } previous && pointerX is { } next ? next - previous : 0;
        (gesture, x) = (held, pointerX);
        float dt = float.IsFinite(seconds) ? Math.Clamp(seconds, 0, .1f) : 0;
        float moving = Math.Clamp(dx / (Math.Max(1, width) * Math.Max(dt, .001f)) * .055f, -.18f, .18f);
        float tension = Math.Clamp(overpull / .12f, -1, 1);
        float target = held == null ? 0 : tension == 0 ? moving :
            MathF.CopySign(Math.Max(Math.Abs(moving), MaxPull * MathF.Sqrt(MathF.Abs(tension))), tension);
        pull += (target - pull) * (1 - MathF.Exp(-dt / .065f));
        // The end being pulled tips away from the viewer.
        return MathF.Abs(pull) < .001f ? pull = 0 : -pull;
    }

    private object? gesture;
    private int? x;
    private float tilt, releaseFrom, idle;

    internal float Sample(object? held, int? pointerX, float seconds)
    {
        if (held == null || !ReferenceEquals(gesture, held))
        {
            gesture = held;
            x = pointerX;
            return tilt = releaseFrom = idle = 0;
        }

        int dx = x is { } previous && pointerX is { } next ? next - previous : 0;
        x = pointerX;
        float dt = float.IsFinite(seconds) ? Math.Clamp(seconds, 0, .25f) : 0;
        if (dx != 0)
        {
            idle = 0;
            float target = Math.Clamp(dx * .012f, -.16f, .16f);
            return releaseFrom = tilt += (target - tilt) * (1 - MathF.Exp(-dt / .008f));
        }

        idle = Math.Min(.20f, idle + dt);
        float t = idle / .20f;
        return tilt = releaseFrom * (1 - t * t * (3 - 2 * t));
    }
}
