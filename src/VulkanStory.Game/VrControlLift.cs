namespace VulkanStory.Game;

internal sealed class VrControlLift
{
    // Settings rebuilds replace stock widgets. Only the visual lift follows a row across rebuilds;
    // pressed gestures and hit testing must always refer to the actual widget.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, string> Rows = new();
    internal static void RememberRow(object widget, string command) => Rows.AddOrUpdate(widget, command);
    private object? control;
    private VrControlDepth depth;
    private float from, current, elapsed;

    internal void Reset() => control = null;

    internal float Sample(object selected, VrControlDepth target, float delta)
    {
        if (selected is Vintagestory.API.Client.GuiElementTextButton && Rows.TryGetValue(selected, out var command))
            selected = command;
        float targetWeight = Weight(target);
        if (!ReferenceEquals(control, selected) && !(control is string key && key.Equals(selected)))
        {
            control = selected;
            depth = target;
            from = current = elapsed = 0;
        }
        else if (target != depth)
        {
            depth = target;
            from = current;
            elapsed = 0;
        }

        if (float.IsFinite(delta)) elapsed += Math.Clamp(delta, 0, .1f);
        bool assignment = control is string;
        float duration = assignment ? target switch
        {
            VrControlDepth.Hover => .16f,
            VrControlDepth.Pressed => .07f,
            _ => .12f
        } : target == VrControlDepth.Hover ? .28f : .10f;
        elapsed = Math.Min(elapsed, duration);
        float t = elapsed / duration;
        if (t == 1) return current = targetWeight;
        float eased = t == 0 ? 0 : !assignment && target == VrControlDepth.Hover
            ? 1 + MathF.Pow(2, -10 * t) * MathF.Sin((t * 10 - .75f) * (2 * MathF.PI / 3))
            : 1 - MathF.Pow(1 - t, 3);
        current = from + (targetWeight - from) * eased;
        return current;
    }

    internal static float Weight(VrControlDepth depth) => depth switch
    {
        VrControlDepth.Pressed => .016f,
        VrControlDepth.Focused => .070f,
        VrControlDepth.Hover => .052f,
        VrControlDepth.Flat => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(depth))
    };
}
