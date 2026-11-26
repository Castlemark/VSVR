using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private readonly Dictionary<GuiDialog, ShelfDraw> dialogShelfLayers = new(ReferenceEqualityComparer.Instance);
    private MeshCache shelfMesh, shelfHoverMesh, shelfPressMesh, shelfDialogButtonMesh;

    private sealed record ShelfDraw(uint PointerRevision, List<ShelfLayer> Layers);
    private readonly record struct ShelfLayer(int Texture, GuiElementItemSlotGridBase? Grid = null,
        GuiElementTextButton? Button = null, VrControlDepth Depth = VrControlDepth.Flat);

    private void RenderShelfLayers(GuiDialog dialog, VrMenuPanelGeometry geometry, Action render)
    {
        int parent = graphics.Stated.UiImageFramebuffer;
        var (button, depth) = !suppressWorldHover && menuRay is { } ray ? SelectWorldButton(dialog, ray) : default;
        var draw = new ShelfDraw(worldPointerRevision, []);
        var layers = draw.Layers;
        var extent = geometry.Extent;
        bool splitOpen = false;
        try
        {
            VrShelfCapture.Render(() => VrControlCapture.Render(render, BeginButton, EndSplit),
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
            return BeginSplit(grid, null, VrControlDepth.Flat, allowScissor: true);
        }

        bool BeginButton(GuiElementTextButton candidate)
        {
            if (!ReferenceEquals(button, candidate) || !BelongsToDialog(candidate)) return false;
            var grid = layers.FindLast(layer => layer.Grid != null && layer.Button == null &&
                VrShelfCapture.IsChild(candidate, layer.Grid)).Grid;
            return BeginSplit(grid, candidate, depth, allowScissor: false);
        }

        bool BelongsToDialog(GuiElement element) =>
            dialog.Composers.Values.Any(composer => VrControlCapture.Contains(composer, element));

        bool BeginSplit(GuiElementItemSlotGridBase? grid, GuiElementTextButton? control,
            VrControlDepth motion, bool allowScissor)
        {
            if (splitOpen || !graphics.CanSplitShelfLayers ||
                !graphics.CanBeginControlCapture(extent, world: true, allowScissor: allowScissor)) return false;
            var target = graphics.TakeShelfLayer(extent);
            layers.Add(new(target.ColorTextureIds[0], grid, control, motion));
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
        var (selected, motion) = draw.PointerRevision == worldPointerRevision && !suppressWorldHover && menuRay is { } ray
            ? SelectWorldButton(dialog, ray) : default;
        foreach (var layer in draw.Layers)
        {
            bool onShelf = layer.Grid != null;
            var depth = layer.Button != null && ReferenceEquals(layer.Button, selected) && layer.Depth == motion &&
                layer.Button is { Visible: true, Enabled: true } ? layer.Depth : VrControlDepth.Flat;
            int mesh = (onShelf, depth) switch
            {
                (true, VrControlDepth.Hover) => GetMesh(ref shelfHoverMesh, geometry, depth, onShelf: true),
                (true, VrControlDepth.Pressed) => GetMesh(ref shelfPressMesh, geometry, depth, onShelf: true),
                (true, _) => GetMesh(ref shelfMesh, geometry, onShelf: true),
                (false, VrControlDepth.Flat) => panel.Mesh,
                _ => GetMesh(ref shelfDialogButtonMesh, geometry, depth)
            };
            dialogTextures.Add(layer.Texture);
            dialogSurfaces.Add(panel with { Mesh = mesh, Texture = layer.Texture });
        }
    }

    private void DisposeShelfLayers()
    {
        foreach (var cache in new[] { shelfMesh, shelfHoverMesh, shelfPressMesh, shelfDialogButtonMesh })
            if (cache.Mesh != 0) Device.DeleteMesh(cache.Mesh);
        graphics.ReleaseShelfLayers();
    }
}
