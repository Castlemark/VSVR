using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

// Intercept the stock interactive draw, not the finished panel or the action callback.
internal static class VrControlCapture
{
    [ThreadStatic] private static Func<GuiElementTextButton, bool>? separate;
    [ThreadStatic] private static Action? finish;
    private static readonly AccessTools.FieldRef<GuiComposer, List<GuiElement>> DrawOrder =
        AccessTools.FieldRefAccess<GuiComposer, List<GuiElement>>("interactiveElementsInDrawOrder");

    internal static GuiElementTextButton? HoverAt(GuiComposer? primary, GuiComposer? secondary, (int X, int Y) point)
    {
        var first = TopAt(primary, point);
        var second = TopAt(secondary, point);
        // Two separate input composers visibly occupying this point: keep flat.
        return first != null && second != null ? null : (first ?? second) as GuiElementTextButton;
    }

    internal static GuiElementTextButton? HoverAt(GuiDialog dialog, (int X, int Y) point)
    {
        GuiElement? top = null;
        foreach (var composer in dialog.Composers.Values)
        {
            if (TopAt(composer, point) is not { } hit) continue;
            if (top != null) return null; // Ambiguous across authored sections.
            top = hit;
        }
        return top as GuiElementTextButton;
    }

    internal static bool Contains(GuiComposer? composer, GuiElement element) =>
        composer is { Enabled: true, Composed: true } && DrawOrder(composer).Contains(element);

    internal static bool HasShelf(GuiComposer composer) =>
        composer.Enabled && DrawOrder(composer).Any(VrShelfCapture.IsGrid);

    internal static GuiElement? TopAt(GuiComposer? composer, (int X, int Y) point)
    {
        if (composer is not { Enabled: true, Composed: true }) return null;
        var ordered = DrawOrder(composer);
        for (int i = ordered.Count - 1; i >= 0; i--)
            if (ordered[i] is not GuiElementTextButton { Visible: false } &&
                ordered[i].IsPositionInside(point.X, point.Y)) return ordered[i];
        return null;
    }

    internal static void Render(Action draw, Func<GuiElementTextButton, bool> begin, Action end)
    {
        var (previousBegin, previousEnd) = (separate, finish);
        (separate, finish) = (begin, end);
        try { draw(); }
        finally { (separate, finish) = (previousBegin, previousEnd); }
    }

    private static MethodInfo Draw => AccessTools.DeclaredMethod(typeof(GuiElementTextButton),
        nameof(GuiElementTextButton.RenderInteractiveElements), [typeof(float)]);
    private static MethodInfo Press => AccessTools.DeclaredMethod(typeof(GuiElementTextButton),
        nameof(GuiElementTextButton.OnMouseDownOnElement), [typeof(ICoreClientAPI), typeof(MouseEvent)]);

    internal static void Validate()
    {
        if (Draw?.GetMethodBody() == null || Press?.GetMethodBody() == null ||
            AccessTools.DeclaredField(typeof(GuiElementTextButton), "currentlyMouseDownOnElement")?.FieldType != typeof(bool))
            throw new InvalidOperationException("Stock button rendering or press profile changed.");
        VrShelfCapture.Validate();
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(Draw, prefix: new HarmonyMethod(typeof(VrControlCapture), nameof(BeforeDraw)),
            finalizer: new HarmonyMethod(typeof(VrControlCapture), nameof(AfterDraw)));
        harmony.Patch(Press, postfix: new HarmonyMethod(typeof(VrControlCapture), nameof(AfterPress)));
        VrShelfCapture.Install(harmony);
    }

    private static void BeforeDraw(GuiElementTextButton __instance, out bool __state)
    {
        __state = separate != null && __instance.GetType() == typeof(GuiElementTextButton) &&
            __instance.Visible && __instance.Enabled && separate(__instance);
    }

    private static void AfterDraw(bool __state)
    {
        if (__state) finish!();
    }

    private static void AfterPress(GuiElementTextButton __instance, MouseEvent __1, bool ___currentlyMouseDownOnElement) =>
        MenuGuiPointer.ObserveButtonPress(__instance, ___currentlyMouseDownOnElement, __1);
}
