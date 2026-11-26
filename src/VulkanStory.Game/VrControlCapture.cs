using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

// Intercept the stock interactive draw, not the finished panel or the action callback.
internal static class VrControlCapture
{
    [ThreadStatic] private static Func<GuiElement, bool>? separate;
    [ThreadStatic] private static Action? finish;
    private static readonly AccessTools.FieldRef<GuiComposer, List<GuiElement>> DrawOrder =
        AccessTools.FieldRefAccess<GuiComposer, List<GuiElement>>("interactiveElementsInDrawOrder");

    internal static GuiElement? HoverAt(GuiComposer? primary, GuiComposer? secondary, (int X, int Y) point)
    {
        var first = TopAt(primary, point);
        var second = TopAt(secondary, point);
        // Two separate input composers visibly occupying this point: keep flat.
        return first != null && second != null ? null : first ?? second;
    }

    internal static GuiElement? HoverAt(GuiDialog dialog, (int X, int Y) point)
    {
        GuiElement? top = null;
        foreach (var composer in dialog.Composers.Values)
        {
            if (TopAt(composer, point) is not { } hit) continue;
            if (top != null) return null; // Ambiguous across authored sections.
            top = hit;
        }
        return top;
    }

    internal static bool Contains(GuiComposer? composer, GuiElement element) =>
        composer is { Enabled: true, Composed: true } && DrawOrder(composer).Contains(element);

    internal static IEnumerable<GuiElement> InteractiveElements(GuiComposer composer) => DrawOrder(composer);

    internal static GuiComposer? FindOwner(IEnumerable<GuiComposer?> sections, GuiElement selected)
    {
        GuiComposer? owner = null;
        foreach (var section in sections)
        {
            if (!Contains(section, selected)) continue;
            if (owner != null && !ReferenceEquals(owner, section)) return null;
            owner = section;
        }
        return owner;
    }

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

    internal static bool Eligible(GuiElement element) =>
        element is GuiElementControl { Enabled: true, InsideClipBounds: null } &&
        (element.GetType() == typeof(GuiElementTextButton) && ((GuiElementTextButton)element).Visible ||
         element.GetType() == typeof(GuiElementToggleButton) || VrControlArtwork.HasBakedArtwork(element.GetType()));

    internal static void Render(Action draw, GuiElement selected, IEnumerable<GuiComposer?> sections,
        Func<GuiElement, bool> begin, Action end)
    {
        if (!Eligible(selected)) { draw(); return; }
        var owner = FindOwner(sections, selected);
        if (owner == null) { draw(); return; }
        if (VrControlArtwork.HasBakedArtwork(selected.GetType()))
        {
            VrControlArtwork.Render(draw, owner, selected, () => begin(selected), end);
            return;
        }
        var (previousBegin, previousEnd) = (separate, finish);
        (separate, finish) = (element => ReferenceEquals(element, selected) && begin(element), end);
        try { draw(); }
        finally { (separate, finish) = (previousBegin, previousEnd); }
    }

    private static MethodInfo Draw => AccessTools.DeclaredMethod(typeof(GuiElementTextButton),
        nameof(GuiElementTextButton.RenderInteractiveElements), [typeof(float)]);
    private static MethodInfo Press => AccessTools.DeclaredMethod(typeof(GuiElementTextButton),
        nameof(GuiElementTextButton.OnMouseDownOnElement), [typeof(ICoreClientAPI), typeof(MouseEvent)]);
    private static MethodInfo ToggleDraw => AccessTools.DeclaredMethod(typeof(GuiElementToggleButton),
        nameof(GuiElement.RenderInteractiveElements));
    private static readonly Type[] OtherPressTypes =
    [
        typeof(GuiElementSwitch), typeof(GuiElementSwitchOld), typeof(GuiElementScrollbar),
        typeof(GuiElementToggleButton), typeof(GuiElementNumberInput), typeof(GuiElementTextInput), typeof(GuiElementTextArea)
    ];
    private static IEnumerable<MethodInfo> OtherPressMethods => OtherPressTypes
        .Select(type => AccessTools.Method(type, nameof(GuiElement.OnMouseDownOnElement)))
        .Select(method => method == null ? null! :
            AccessTools.DeclaredMethod(method.DeclaringType, nameof(GuiElement.OnMouseDownOnElement))).Distinct();

    internal static void Validate()
    {
        if (Draw?.GetMethodBody() == null || Press?.GetMethodBody() == null || ToggleDraw?.GetMethodBody() == null ||
            OtherPressMethods.Any(method => method?.GetMethodBody() == null) ||
            AccessTools.DeclaredField(typeof(GuiElementTextButton), "currentlyMouseDownOnElement")?.FieldType != typeof(bool))
            throw new InvalidOperationException("Stock button rendering or press profile changed.");
        VrShelfCapture.Validate();
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(Draw, prefix: new HarmonyMethod(typeof(VrControlCapture), nameof(BeforeDraw)),
            finalizer: new HarmonyMethod(typeof(VrControlCapture), nameof(AfterDraw)));
        harmony.Patch(Press, postfix: new HarmonyMethod(typeof(VrControlCapture), nameof(AfterPress)));
        harmony.Patch(ToggleDraw, prefix: new HarmonyMethod(typeof(VrControlCapture), nameof(BeforeDraw)),
            finalizer: new HarmonyMethod(typeof(VrControlCapture), nameof(AfterDraw)));
        foreach (var method in OtherPressMethods)
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(VrControlCapture), nameof(AfterOtherPress)));
        VrShelfCapture.Install(harmony);
    }

    private static void BeforeDraw(GuiElement __instance, out bool __state)
    {
        __state = separate != null && Eligible(__instance) && separate(__instance);
    }

    private static void AfterDraw(bool __state)
    {
        if (__state) finish!();
    }

    private static void AfterPress(GuiElementTextButton __instance, MouseEvent __1, bool ___currentlyMouseDownOnElement) =>
        MenuGuiPointer.ObserveControlPress(__instance, ___currentlyMouseDownOnElement, __1);

    private static void AfterOtherPress(GuiElement __instance, MouseEvent __1)
    {
        if (MenuGuiPointer.IsPrimaryDispatch(__1) && Eligible(__instance) &&
            (Array.IndexOf(OtherPressTypes, __instance.GetType()) >= 0 || __instance is GuiElementCompactScrollbar))
            MenuGuiPointer.ObserveControlPress(__instance, __instance is GuiElementScrollbar scrollbar
                ? scrollbar.mouseDownOnScrollbarHandle : __1.Handled, __1);
    }
}
