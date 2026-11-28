using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Game.Input;
using VulkanStory.Settings;

namespace VulkanStory.Game;

// Intercept the stock interactive draw, not the finished panel or the action callback.
internal static class VrControlCapture
{
    [ThreadStatic] private static Func<GuiElement, bool>? separate;
    [ThreadStatic] private static Action? finish;
    private static readonly AccessTools.FieldRef<GuiComposer, List<GuiElement>> DrawOrder =
        AccessTools.FieldRefAccess<GuiComposer, List<GuiElement>>("interactiveElementsInDrawOrder");

    internal static GuiElement? HoverAt(GuiComposer? primary, GuiComposer? secondary, (int X, int Y) point,
        bool skipPassiveTooltips = false)
    {
        var first = TopAt(primary, point, skipPassiveTooltips);
        var second = TopAt(secondary, point, skipPassiveTooltips);
        // Two separate input composers visibly occupying this point: keep flat.
        return first != null && second != null ? null : first ?? second;
    }

    internal static GuiElement? HoverAt(GuiDialog dialog, (int X, int Y) point, bool skipPassiveTooltips = false)
    {
        GuiElement? top = null;
        foreach (var composer in dialog.Composers.Values)
        {
            if (TopAt(composer, point, skipPassiveTooltips) is not { } hit) continue;
            if (top != null) return null; // Ambiguous across authored sections.
            top = hit;
        }
        return top;
    }

    internal static bool Contains(GuiComposer? composer, GuiElement element) =>
        composer is { Enabled: true, Composed: true } && (DrawOrder(composer).Contains(element) ||
            SettingsViewport(composer, element) != null);

    internal static IEnumerable<GuiElement> InteractiveElements(GuiComposer composer) => DrawOrder(composer);

    internal static IEnumerable<GuiElement> ControlElements(GuiComposer composer)
    {
        foreach (var element in DrawOrder(composer))
        {
            yield return element;
            if (element is SettingsScrollContent { Content: { Enabled: true, Composed: true } child })
                foreach (var widget in DrawOrder(child))
                    yield return widget;
        }
    }

    internal static SettingsScrollContent? SettingsViewport(GuiComposer root, GuiElement widget) =>
        DrawOrder(root).OfType<SettingsScrollContent>().FirstOrDefault(viewport =>
            viewport.Content is { Enabled: true, Composed: true } child && DrawOrder(child).Contains(widget));

    internal static GuiComposer ArtworkOwner(GuiComposer root, GuiElement widget) =>
        SettingsViewport(root, widget)?.Content ?? root;

    internal static SettingsScrollContent? SettingsViewport(IEnumerable<GuiComposer?> sections, GuiElement widget) =>
        FindOwner(sections, widget) is { } owner ? SettingsViewport(owner, widget) : null;

    internal static bool FitsSettingsViewport(SettingsScrollContent viewport, GuiElement widget)
    {
        // Keep scrolled/partly clipped controls flat. At the body's own edge,
        // the composed texture already ends, so there is no baked fringe beyond it.
        const int fringe = 4;
        var (clip, body, b) = (viewport.Bounds, viewport.Content.Bounds, widget.Bounds);
        double right = b.renderX + b.OuterWidth, bottom = b.renderY + b.OuterHeight;
        double clipRight = clip.renderX + clip.InnerWidth, clipBottom = clip.renderY + clip.InnerHeight;
        return b.renderX >= clip.renderX && b.renderY >= clip.renderY &&
            right <= clipRight && bottom <= clipBottom &&
            Math.Max(body.renderX, b.renderX - fringe) >= clip.renderX &&
            Math.Max(body.renderY, b.renderY - fringe) >= clip.renderY &&
            Math.Min(body.renderX + body.OuterWidth, right + fringe) <= clipRight &&
            Math.Min(body.renderY + body.OuterHeight, bottom + fringe) <= clipBottom;
    }

    internal static bool AllowsSettingsScissor(SettingsScrollContent? viewport, GuiElement widget) =>
        viewport != null && IsSettingsScissor(viewport, widget, viewport.Content.Api.Render.ScissorStack);

    internal static bool IsSettingsScissor(SettingsScrollContent viewport, GuiElement widget, Stack<ElementBounds> stack) =>
        stack.Count == 1 && ReferenceEquals(stack.Peek(), viewport.Bounds) && FitsSettingsViewport(viewport, widget);

    internal static bool HasAuthoredCover(IEnumerable<GuiComposer?> sections, GuiElement selected)
    {
        var bounds = selected.Bounds;
        bool afterSelected = false;
        foreach (var section in sections)
        {
            if (section is not { Enabled: true, Composed: true }) continue;
            foreach (var element in ControlElements(section))
            {
                if (ReferenceEquals(element, selected))
                {
                    afterSelected = true;
                    continue;
                }
                // Ordinary controls are siblings, not an authored cover over the selected widget.
                if (!afterSelected || element is GuiElementControl) continue;
                var other = element.Bounds;
                if (bounds.renderX < other.renderX + other.OuterWidth && other.renderX < bounds.renderX + bounds.OuterWidth &&
                    bounds.renderY < other.renderY + other.OuterHeight && other.renderY < bounds.renderY + bounds.OuterHeight)
                    return true;
            }
        }
        return false;
    }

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

    internal static GuiElement? TopAt(GuiComposer? composer, (int X, int Y) point, bool skipPassiveTooltips = false)
    {
        if (composer is not { Enabled: true, Composed: true }) return null;
        var ordered = DrawOrder(composer);
        for (int i = ordered.Count - 1; i >= 0; i--)
        {
            var element = ordered[i];
            if (element is GuiElementTextButton { Visible: false } ||
                (skipPassiveTooltips && element.GetType() == typeof(GuiElementHoverText)) ||
                !element.IsPositionInside(point.X, point.Y)) continue;
            if (element is SettingsScrollContent viewport && viewport.Bounds.PointInside(point.X, point.Y) &&
                TopAt(viewport.Content, point, skipPassiveTooltips: true) is { } widget &&
                FitsSettingsViewport(viewport, widget))
                return widget;
            return element;
        }
        return null;
    }

    internal static bool IsDisabled(GuiElement? element) => element is GuiElementControl { Enabled: false };

    internal static bool Eligible(GuiElement element) =>
        element is GuiElementControl { InsideClipBounds: null } && !IsDisabled(element) &&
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
            VrControlArtwork.Render(draw, ArtworkOwner(owner, selected), selected, () => begin(selected), end,
                SettingsViewport(owner, selected));
            return;
        }
        Render(draw, element => ReferenceEquals(element, selected) && begin(element), end);
    }

    internal static void Render(Action draw, Func<GuiElement, bool> begin, Action end)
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
        VrGuiEntityPreview.Validate();
        VrMenuCellCapture.Validate();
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
        VrGuiEntityPreview.Install(harmony);
        VrMenuCellCapture.Install(harmony);
        VrMapAnnotationCapture.Install(harmony);
        VrPanelRelief.Install(harmony);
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
        MenuGuiPointer.ObserveControlPress(__instance, __instance.Enabled && ___currentlyMouseDownOnElement, __1);

    private static void AfterOtherPress(GuiElement __instance, MouseEvent __1)
    {
        if (MenuGuiPointer.IsPrimaryDispatch(__1) && Eligible(__instance) &&
            (Array.IndexOf(OtherPressTypes, __instance.GetType()) >= 0 || __instance is GuiElementCompactScrollbar))
            MenuGuiPointer.ObserveControlPress(__instance, __instance is GuiElementScrollbar scrollbar
                ? scrollbar.mouseDownOnScrollbarHandle : __1.Handled, __1);
    }
}
