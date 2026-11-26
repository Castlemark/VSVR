using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;

namespace VulkanStory.Game;

internal static class VrShelfCapture
{
    [ThreadStatic] private static Func<GuiElementItemSlotGridBase, bool>? begin;
    [ThreadStatic] private static Action? end;

    internal static bool IsGrid(GuiElement element) =>
        element.GetType() == typeof(GuiElementItemSlotGrid) ||
        element.GetType() == typeof(GuiElementItemSlotGridExcl);

    internal static bool IsChild(GuiElement element, GuiElementItemSlotGridBase grid)
    {
        for (var bounds = element.Bounds.ParentBounds; bounds != null; bounds = bounds.ParentBounds)
            if (ReferenceEquals(bounds, grid.Bounds)) return true;
        return false;
    }

    internal static void Render(Action draw, Func<GuiElementItemSlotGridBase, bool> start, Action finish)
    {
        var previous = (begin, end);
        (begin, end) = (start, finish);
        try { draw(); }
        finally { (begin, end) = previous; }
    }

    private static MethodInfo Draw => AccessTools.DeclaredMethod(typeof(GuiElementItemSlotGridBase),
        nameof(GuiElement.RenderInteractiveElements), [typeof(float)]);

    internal static void Validate()
    {
        if (Draw?.GetMethodBody() == null)
            throw new InvalidOperationException("Stock slot grid rendering profile changed.");
    }

    internal static void Install(Harmony harmony) =>
        harmony.Patch(Draw, prefix: new HarmonyMethod(typeof(VrShelfCapture), nameof(BeforeDraw)),
            finalizer: new HarmonyMethod(typeof(VrShelfCapture), nameof(AfterDraw)));

    private static void BeforeDraw(GuiElementItemSlotGridBase __instance, out bool __state) =>
        __state = begin != null && IsGrid(__instance) && begin(__instance);

    private static void AfterDraw(bool __state)
    {
        if (__state) end!();
    }
}
