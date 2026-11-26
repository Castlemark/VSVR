using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private readonly Dictionary<GuiDialog, ShelfDraw> dialogShelfLayers = new(ReferenceEqualityComparer.Instance);
    private MeshCache shelfMesh, shelfHoverMesh, shelfPressMesh, shelfFocusMesh, shelfDialogButtonMesh, shelfDropdownMesh;

    private sealed record ShelfDraw(uint PointerRevision, List<ShelfLayer> Layers);
    private readonly record struct ShelfLayer(int Texture, GuiElementItemSlotGridBase? Grid = null,
        GuiElement? Widget = null, ControlPose Pose = default, bool Held = false, float? DropdownHinge = null);

    private void RenderShelfLayers(GuiDialog dialog, VrMenuPanelGeometry geometry, Action render)
    {
        int parent = graphics.Stated.UiImageFramebuffer;
        var (widget, held) = !suppressWorldHover && menuRay is { } ray ? SelectWorldControl(dialog, ray) : default;
        var (pose, hinge) = widget != null ? WorldControlPose(widget, held, geometry) : default;
        var draw = new ShelfDraw(worldPointerRevision, []);
        var layers = draw.Layers;
        var extent = geometry.Extent;
        bool splitOpen = false;
        try
        {
            VrShelfCapture.Render(() =>
                {
                    if (widget == null) render();
                    else RenderPanelControl(render, widget, dialog.Composers.Values, extent,
                        () => !splitOpen && graphics.CanSplitShelfLayers && CanCaptureWorldControl(extent), BeginControl, EndSplit);
                },
                BeginGrid, EndSplit);
        }
        finally
        {
            if (layers.Count != 0) graphics.SelectWorldDialogFramebuffer(parent);
        }
        if (layers.Count != 0) dialogShelfLayers.Add(dialog, draw);

        bool BeginGrid(GuiElementItemSlotGridBase grid)
        {
            if (!BelongsToDialog(grid) || !VisibleGrid(grid)) return false;
            return BeginSplit(grid, null, allowScissor: true);
        }

        bool BeginControl(GuiElement candidate)
        {
            var grid = layers.FindLast(layer => layer.Grid != null && layer.Widget == null &&
                VrShelfCapture.IsChild(candidate, layer.Grid)).Grid;
            return BeginSplit(grid, candidate, allowScissor: false);
        }

        bool BelongsToDialog(GuiElement element) =>
            dialog.Composers.Values.Any(composer => VrControlCapture.Contains(composer, element));

        bool BeginSplit(GuiElementItemSlotGridBase? grid, GuiElement? control, bool allowScissor)
        {
            if (splitOpen || !graphics.CanSplitShelfLayers ||
                !graphics.CanBeginControlCapture(extent, world: true, allowScissor: allowScissor)) return false;
            var target = graphics.TakeShelfLayer(extent);
            layers.Add(new(target.ColorTextureIds[0], grid, control, control != null ? pose : default, held,
                control != null ? hinge : null));
            graphics.BindShelfLayer(target, parent);
            splitOpen = true;
            return true;
        }

        void EndSplit()
        {
            var foreground = graphics.TakeShelfLayer(extent);
            graphics.BindShelfLayer(foreground, parent);
            layers.Add(new(foreground.ColorTextureIds[0]));
            splitOpen = false;
        }
    }

    private bool VisibleGrid(GuiElementItemSlotGridBase grid)
    {
        if (grid.SlotBounds is not { Length: > 0 } slots || grid.renderedSlots.Count == 0) return false;
        if (!graphics.Stated.ScissorEnabled) return grid.InsideClipBounds == null;
        if (grid.InsideClipBounds == null) return false; // Unidentified custom scissor.

        // Keep the stock scissor active on the separate target. If the
        // viewport cuts through slot artwork, keep the grid flat rather than
        // reprojecting a visible cut edge in front of its frame.
        var clip = graphics.Stated.Scissor;
        double left = clip.Offset.X, right = left + clip.Extent.Width;
        double bottom = workspace.Extent.Height - clip.Offset.Y, top = bottom - clip.Extent.Height;
        bool visible = false;
        for (int i = 0; i < slots.Length && i < grid.renderedSlots.Count; i++)
        {
            var slot = slots[i];
            // Stock highlight extends two pixels beyond a cell.
            double x = (int)slot.renderX - 2, y = (int)slot.renderY - 2;
            double r = x + slot.OuterWidthInt + 4, b = y + slot.OuterHeightInt + 4;
            if (r <= left || x >= right || b <= top || y >= bottom) continue;
            if (x < left || r > right || y < top || b > bottom) return false;
            visible = true;
        }
        return visible;
    }

    private void ResolveShelfLayers()
    {
        foreach (var (dialog, draw) in dialogShelfLayers)
        {
            if (workspace.GeometryFor(dialog) != null && workspace.ViewGeometry is { } basis &&
                workspace.Modal == null && workspace.SharesCylinder(basis) &&
                !coverageRequests.ContainsKey(dialog) && draw.Layers.All(layer => layer.Grid == null ||
                    dialog.Composers.Values.Any(composer => VrControlCapture.Contains(composer, layer.Grid))))
                continue;
            graphics.FlattenShelfLayers(capturedDialogs[dialog], workspace.Extent, draw.Layers.Select(layer => layer.Texture));
            draw.Layers.Clear();
        }
    }

    private void AddShelfSurfaces(GuiDialog dialog, VrMenuPanelGeometry geometry)
    {
        if (!dialogShelfLayers.TryGetValue(dialog, out var draw) || draw.Layers.Count == 0) return;
        VulkanDevice.MenuSurface panel = dialogSurfaces[^1];
        var (selected, held) = draw.PointerRevision == worldPointerRevision && !suppressWorldHover && menuRay is { } ray
            ? SelectWorldControl(dialog, ray) : default;
        foreach (var layer in draw.Layers)
        {
            bool onShelf = layer.Grid != null;
            var motion = layer.Widget != null && ReferenceEquals(layer.Widget, selected) && layer.Held == held
                ? layer.Pose : default;
            var depth = motion.Depth;
            int mesh = depth != VrControlDepth.Flat && layer.DropdownHinge is { } hinge
                ? GetMesh(ref shelfDropdownMesh, geometry, depth, hinge, onShelf)
                : (onShelf, depth) switch
            {
                (true, VrControlDepth.Hover) => GetMesh(ref shelfHoverMesh, geometry, depth, onShelf: true),
                (true, VrControlDepth.Pressed) => GetMesh(ref shelfPressMesh, geometry, depth, onShelf: true),
                (true, VrControlDepth.Focused) => GetMesh(ref shelfFocusMesh, geometry, depth, onShelf: true),
                (true, _) => GetMesh(ref shelfMesh, geometry, onShelf: true),
                (false, VrControlDepth.Flat) => panel.Mesh,
                _ => GetMesh(ref shelfDialogButtonMesh, geometry, depth)
            };
            dialogTextures.Add(layer.Texture);
            dialogSurfaces.Add(panel with { Mesh = mesh, Texture = layer.Texture,
                Model = motion.Transform(geometry, onShelf) * panel.Model });
        }
    }

    private void DisposeShelfLayers()
    {
        foreach (var cache in new[] { shelfMesh, shelfHoverMesh, shelfPressMesh, shelfFocusMesh, shelfDialogButtonMesh, shelfDropdownMesh })
            if (cache.Mesh != 0) Device.DeleteMesh(cache.Mesh);
        graphics.ReleaseShelfLayers();
    }
}
