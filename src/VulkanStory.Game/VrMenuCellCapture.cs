using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using CellList = Vintagestory.API.Client.GuiElementCellList<Vintagestory.API.Client.SavegameCellEntry>;

namespace VulkanStory.Game;

internal static class VrMenuCellCapture
{
    [ThreadStatic] private static CaptureScope? scope;
    private static readonly AccessTools.FieldRef<CellList, List<IGuiElementCell>> Visible =
        AccessTools.FieldRefAccess<CellList, List<IGuiElementCell>>("visibleCells");

    private readonly record struct CaptureScope(Func<GuiElementMainMenuCell, ICoreClientAPI, float, bool> Cell,
        GuiElementHoverText? Tooltip, Func<GuiElementHoverText, float, bool> DrawTooltip);

    internal readonly record struct Part(GuiElementMainMenuCell Cell, bool Edit, int Left, int Top,
        int Split, int Right, int Bottom)
    {
        internal int Start => Edit ? Split : Left;
        internal int End => Edit ? Right : Split;
        internal bool Contains(int x, int y) => x >= Start && x < End && y >= Top && y < Bottom;
    }

    internal static Part? At(GuiElement? element, (int X, int Y) point)
    {
        if (element is not CellList list || !list.Bounds.ParentBounds.PointInside(point.X, point.Y)) return null;
        foreach (var candidate in Visible(list))
            if (candidate is GuiElementMainMenuCell cell && At(cell, point) is { } part) return part;
        return null;
    }

    internal static bool IsCurrent(GuiComposer owner, Part part) =>
        At(owner, ((part.Start + part.End) / 2, (part.Top + part.Bottom) / 2)) == part;

    internal static Part? At(GuiComposer? owner, (int X, int Y) point) =>
        At(VrControlCapture.TopAt(owner, point, skipPassiveTooltips: true), point);

    internal static Part? At(GuiElementMainMenuCell cell, (int X, int Y) point)
    {
        if (cell.GetType() != typeof(GuiElementMainMenuCell) || !cell.ShowModifyIcons ||
            cell.OnMouseDownOnCellLeft == null || cell.OnMouseDownOnCellRight == null ||
            !cell.IsPositionInside(point.X, point.Y)) return null;
        var b = cell.Bounds;
        int x = (int)b.absX, y = (int)b.absY;
        // Stock mouse-up chooses Edit only when the coordinate is strictly past this boundary.
        int split = (int)Math.Floor(b.absX + b.InnerWidth - GuiElement.scaled(GuiElementMainMenuCell.unscaledRightBoxWidth)) + 1;
        var part = new Part(cell, point.X >= split, x, y, split, x + b.OuterWidthInt, y + b.OuterHeightInt);
        return split > x && split < part.Right && part.Contains(point.X, point.Y) ? part : null;
    }

    internal static GuiElementHoverText? WorldTooltip(GuiComposer owner, Part part)
    {
        if (owner.GetElement("worldstable") is not CellList list) return null;
        int index = list.elementCells.IndexOf(part.Cell);
        // Singleplayer adds one hover element per world, parented to that row's bounds.
        return index >= 0 && owner.GetElement($"hover-{index}") is GuiElementHoverText tooltip &&
            tooltip.GetType() == typeof(GuiElementHoverText) && ReferenceEquals(tooltip.Bounds.ParentBounds, part.Cell.Bounds)
            ? tooltip : null;
    }

    private static MethodInfo DrawCell => AccessTools.DeclaredMethod(typeof(GuiElementMainMenuCell),
        nameof(GuiElementMainMenuCell.OnRenderInteractiveElements), [typeof(ICoreClientAPI), typeof(float)]);
    private static MethodInfo DrawTooltip => AccessTools.DeclaredMethod(typeof(GuiElementHoverText),
        nameof(GuiElementHoverText.RenderInteractiveElements), [typeof(float)]);

    internal static void Validate()
    {
        if (DrawCell?.GetMethodBody() == null || DrawTooltip?.GetMethodBody() == null)
            throw new InvalidOperationException("Stock menu cell rendering profile changed.");
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(DrawCell, prefix: new HarmonyMethod(typeof(VrMenuCellCapture), nameof(BeforeDrawCell)));
        harmony.Patch(DrawTooltip, prefix: new HarmonyMethod(typeof(VrMenuCellCapture), nameof(BeforeDrawTooltip)));
    }

    internal static void Render(Action draw, Func<GuiElementMainMenuCell, ICoreClientAPI, float, bool> capture,
        GuiElementHoverText? tooltip, Func<GuiElementHoverText, float, bool> drawTooltip)
    {
        var previous = scope;
        scope = new CaptureScope(capture, tooltip, drawTooltip);
        try { draw(); }
        finally { scope = previous; }
    }

    private static bool BeforeDrawCell(GuiElementMainMenuCell __instance, ICoreClientAPI __0, float __1)
    {
        if (scope is not { } current) return true;
        scope = null;
        try { return !current.Cell(__instance, __0, __1); }
        finally { scope = current; }
    }

    private static bool BeforeDrawTooltip(GuiElementHoverText __instance, float __0)
    {
        if (scope is not { } current || !ReferenceEquals(current.Tooltip, __instance)) return true;
        scope = null;
        try { return !current.DrawTooltip(__instance, __0); }
        finally { scope = current; }
    }
}
