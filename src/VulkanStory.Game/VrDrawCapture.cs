namespace VulkanStory.Game;

internal static class VrDrawCapture<T>
{
    [ThreadStatic] internal static Func<T, bool>? Begin;
    [ThreadStatic] internal static Action? End;

    internal static void Render(Action draw, Func<T, bool> begin, Action end)
    {
        var previous = (Begin, End);
        (Begin, End) = (begin, end);
        try { draw(); }
        finally { (Begin, End) = previous; }
    }
}
