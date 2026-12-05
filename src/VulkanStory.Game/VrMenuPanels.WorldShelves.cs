using System.Numerics;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private readonly Dictionary<GuiDialog, ShelfDraw> dialogShelfLayers = new(ReferenceEqualityComparer.Instance);
    private readonly List<VulkanDevice.MenuSurface> dialogItemSurfaces = [];
    private MeshCache shelfMesh, recessedShelfMesh, clippedWellShelfMesh, raisedShelfMesh;

    private sealed record ShelfDraw(uint PointerRevision, List<ShelfLayer> Layers);
    private readonly record struct ShelfLayer(int Texture, GuiElementItemSlotGridBase? Grid = null,
        GuiElement? Widget = null, ControlPose Pose = default, bool Held = false,
        Vector4? Clip = null, GameGraphicsAdapter.StereoShelfImages Stereo = default, bool Preview = false);

    private void RenderShelfLayers(GuiDialog dialog, VrMenuPanelGeometry geometry, Action render)
    {
        int parent = graphics.Stated.UiImageFramebuffer;
        var sections = dialog.Composers.Values.ToArray();
        var (widget, held) = !suppressWorldHover && menuRay is { } ray ? SelectWorldControl(dialog, ray) : default;
        if (widget == null && !suppressWorldHover && ReferenceEquals(dialog, menuRay?.Dialog) && !input.WorldPointerPressed)
            StockControlPose(null, null, default, world: true, 0);
        var pose = widget != null ? WorldControlPose(dialog, widget, held, geometry) : default;
        var draw = new ShelfDraw(workspace.LayoutRevision, []);
        var layers = draw.Layers;
        var extent = geometry.Extent;
        bool splitOpen = false;
        bool stockSplit = false;
        float? equipmentSurfaceDepth = null;
        try
        {
            VrGuiEntityPreview.Render(() => VrShelfCapture.Render(() =>
                {
                    if (widget == null) render();
                    else RenderPanelControl(render, widget, sections, extent,
                        () => !splitOpen && CanCaptureWorldControl(extent), BeginControl, EndSplit);
                },
                BeginGrid, EndSplit), BeginPreview, EndSplit);
        }
        finally
        {
            graphics.EndStereoShelf();
            if (layers.Count != 0) graphics.SelectWorldDialogFramebuffer(parent);
        }
        if (layers.Count != 0) dialogShelfLayers.Add(dialog, draw);

        GameGraphicsAdapter? BeginPreview(float x, float y)
        {
            if (splitOpen || Device.OpenXr == null || !graphics.CanSplitShelfLayers) return null;
            var support = ResolveDialogRelief(dialog, geometry).ForControl(new(x / extent.Width, y / extent.Height));
            return BeginSplit(null, allowScissor: true, stereoGeometry: support, preview: true) ? graphics : null;
        }

        bool BeginGrid(GuiElementItemSlotGridBase grid)
        {
            if (workspace.Modal != null || PanelRaise <= 0 || grid.SlotBounds is not { Length: > 0 } ||
                !BelongsToDialog(grid)) return false;
            Vector4? clip = null;
            bool insideWell = false;
            var supported = ResolveDialogRelief(dialog, geometry);
            if (graphics.Stated.ScissorEnabled && grid.InsideClipBounds != null)
            {
                var scissor = graphics.Stated.Scissor;
                float x = scissor.Offset.X, right = x + scissor.Extent.Width;
                float bottom = extent.Height - scissor.Offset.Y, top = bottom - scissor.Extent.Height;
                clip = new(x, top, right, bottom);
                var (center, halfSize) = ShelfFootprint(grid, extent, clip);
                insideWell = supported.Relief?.ContainsRecess(center - halfSize, center + halfSize) == true;
            }
            if (!VisibleGrid(grid, clip, insideWell)) return false;
            var support = ShelfSupport(supported, grid, clip);
            bool captureStereo = support.OnShelf && Device.OpenXr != null && grid.renderedSlots.Values.Any(slot => !slot.Empty);
            float? equipmentDepth = null;
            if (captureStereo && VrShelfCapture.IsEquipmentGrid(grid))
            {
                // Stock Character grids are unscrolled siblings. Include even the
                // empty grids so swapping gear does not move the common face.
                equipmentSurfaceDepth ??= sections.Where(section => section is { Enabled: true, Composed: true })
                    .SelectMany(VrControlCapture.InteractiveElements).OfType<GuiElementItemSlotGridBase>()
                    .Where(candidate => VrShelfCapture.IsGrid(candidate) && VrShelfCapture.IsEquipmentGrid(candidate) &&
                        candidate.InsideClipBounds == null)
                    .Select(candidate => ShelfSupport(supported, candidate, null))
                    .Where(candidate => candidate.OnShelf)
                    .Select(candidate => candidate.Geometry.ShelfFaceDepth)
                    .DefaultIfEmpty(support.Geometry.ShelfFaceDepth).Max();
                equipmentDepth = Math.Max(equipmentSurfaceDepth.Value, support.Geometry.ShelfFaceDepth);
            }
            return BeginSplit(grid, allowScissor: true, clip: clip,
                stereoGeometry: captureStereo ? support.Geometry : null,
                equipmentDepth: equipmentDepth);
        }

        bool BeginControl(GuiElement candidate)
        {
            if (splitOpen || !graphics.CanSplitStockControlLayer ||
                !graphics.CanBeginControlCapture(extent, world: true,
                    allowScissor: VrControlCapture.AllowsSettingsScissor(VrControlCapture.SettingsViewport(sections, candidate), candidate)))
                return false;
            var grid = layers.FindLast(layer => layer.Grid != null && layer.Widget == null &&
                VrShelfCapture.IsChild(candidate, layer.Grid)).Grid;
            layers.Add(new(graphics.BindStockControlLayer(extent, parent), grid, candidate, pose, held));
            splitOpen = stockSplit = true;
            return true;
        }

        bool BelongsToDialog(GuiElement element) =>
            dialog.Composers.Values.Any(composer => VrControlCapture.Contains(composer, element));

        bool BeginSplit(GuiElementItemSlotGridBase? grid, bool allowScissor, Vector4? clip = null,
            VrMenuPanelGeometry? stereoGeometry = null, bool preview = false, float? equipmentDepth = null)
        {
            if (splitOpen || !graphics.CanSplitShelfLayers ||
                !graphics.CanBeginControlCapture(extent, world: true, allowScissor: allowScissor)) return false;
            var target = graphics.TakeShelfLayer(extent);
            layers.Add(new(target.ColorTextureIds[0], grid, Clip: clip, Preview: preview));
            var viewport = graphics.Stated.Viewport;
            graphics.BindShelfLayer(target, parent);
            if (preview) graphics.Stated.Viewport = viewport;
            if (stereoGeometry is { } support && Device.OpenXr is { } xr)
                graphics.BeginStereoShelf(target, support, xr, raised: !preview, equipmentDepth: equipmentDepth);
            splitOpen = true;
            return true;
        }

        void EndSplit()
        {
            if (stockSplit)
            {
                layers.Add(new(graphics.BindStockControlLayer(extent, parent)));
                splitOpen = stockSplit = false;
                return;
            }
            layers[^1] = layers[^1] with { Stereo = graphics.EndStereoShelf() };
            var foreground = graphics.TakeShelfLayer(extent);
            graphics.BindShelfLayer(foreground, parent);
            layers.Add(new(foreground.ColorTextureIds[0]));
            splitOpen = false;
        }
    }

    private bool VisibleGrid(GuiElementItemSlotGridBase grid, Vector4? clip, bool insideWell)
    {
        if (grid.SlotBounds is not { Length: > 0 } slots || grid.renderedSlots.Count == 0) return false;
        if (!graphics.Stated.ScissorEnabled) return grid.InsideClipBounds == null;
        if (clip is not { } bounds) return false;
        var (left, top, right, bottom) = (bounds.X, bounds.Y, bounds.Z, bounds.W);
        bool visible = false;
        for (int i = 0; i < slots.Length && i < grid.renderedSlots.Count; i++)
        {
            var slot = slots[i];
            // Stock highlight extends two pixels beyond a cell.
            double x = (int)slot.renderX - 2, y = (int)slot.renderY - 2;
            double r = x + slot.OuterWidthInt + 4, b = y + slot.OuterHeightInt + 4;
            if (r <= left || x >= right || b <= top || y >= bottom) continue;
            if (!insideWell && (x < left || r > right || y < top || b > bottom)) return false;
            visible = true;
        }
        return visible;
    }

    private void ResolveShelfLayers()
    {
        foreach (var (dialog, draw) in dialogShelfLayers)
        {
            if (workspace.GeometryFor(dialog) != null && workspace.ViewGeometry is { } basis &&
                (ReferenceEquals(workspace.Modal, dialog) || workspace.Modal == null && workspace.SharesCylinder(basis)) &&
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
        VulkanDevice.MenuSurface panel = dialogSurfaces[^1] with { SurfaceShadows = null };
        var (selected, held) = draw.PointerRevision == workspace.LayoutRevision && !suppressWorldHover && menuRay is { } ray
            ? SelectWorldControl(dialog, ray) : default;
        VulkanDevice.MenuSurface? raised = null;
        foreach (var layer in draw.Layers)
        {
            var (shelfGeometry, footprint, clippedWell, onShelf) = ShelfSupport(geometry, layer.Grid, layer.Clip);
            if (onShelf && layer.Widget == null && dialogReliefs.TryGetValue(dialog, out var relief))
                relief.Shelves.Add((footprint.Center - footprint.HalfSize, footprint.Center + footprint.HalfSize,
                    shelfGeometry.ShelfFaceDepth));
            var motion = layer.Widget != null && ReferenceEquals(layer.Widget, selected) && layer.Held == held
                ? layer.Pose : default;
            var depth = motion.Depth;
            var face = new ControlFace(geometry, motion, onShelf, shelfGeometry.ShelfLift);
            if (depth != VrControlDepth.Flat && layer.Widget is { } widget)
            {
                worldRaised = RememberRaised(widget, dialog.Composers.Values, dialog, face);
                worldControl = new(dialog, widget, motion, held, layer.Texture);
            }
            int mesh = onShelf ? RestingShelfMesh(shelfGeometry, clippedWell) : panel.Mesh;
            dialogTextures.Add(layer.Texture);
            bool separatedItems = onShelf && layer.Stereo.Items != 0;
            var surface = panel with { Mesh = mesh, Texture = separatedItems ? layer.Stereo.Chrome : layer.Texture,
                RightEyeTexture = layer.Preview ? layer.Stereo.RightEye : 0,
                HeightField = onShelf || depth != VrControlDepth.Flat ? null : panel.HeightField,
                WritePanelDepth = !(layer.Widget != null && motion.PreserveForeground),
                ArtworkOpacityCorrection = layer.Widget != null && PreservesStockOpacity(layer.Widget) ? 0 :
                    onShelf ? ControlArtworkCorrection :
                    layer.Preview ? 0 : panel.ArtworkOpacityCorrection,
                Shadow = onShelf && layer.Widget == null && footprint.HalfSize.X > 0 && footprint.HalfSize.Y > 0
                    ? SurfaceShadow(panel, geometry, footprint.Center, footprint.HalfSize, .22f, maskReceiver: true) : null };
            if (depth != VrControlDepth.Flat)
                surface = BuildControlSurface(surface, face);
            // The eye images are already rasterized for this support mesh.
            // Compose them late without depth testing a proxy plane where the
            // mesh itself has depth, and retain the original desktop slice.
            if (separatedItems)
                dialogItemSurfaces.Add(surface with { Texture = layer.Stereo.Items, RightEyeTexture = layer.Stereo.RightEye,
                    PanelDepth = false, Shadow = null, ArtworkOpacityCorrection = 0 });
            if (depth == VrControlDepth.Flat || motion.PreserveForeground) dialogSurfaces.Add(surface);
            else raised = surface;
        }
            if (raised is { } overlay) dialogSurfaces.Add(overlay);

            int RestingShelfMesh(VrMenuPanelGeometry support, bool clippedWell) => support.SurfaceOffset switch
            {
                < 0 when clippedWell => GetMesh(ref clippedWellShelfMesh, support, onShelf: true),
                < 0 => GetMesh(ref recessedShelfMesh, support, onShelf: true),
                > 0 => GetMesh(ref raisedShelfMesh, support, onShelf: true),
                _ => GetMesh(ref shelfMesh, support, onShelf: true)
            };
        }

        private static (VrMenuPanelGeometry Geometry, (Vector2 Center, Vector2 HalfSize) Footprint, bool ClippedWell, bool OnShelf)
            ShelfSupport(VrMenuPanelGeometry geometry, GuiElementItemSlotGridBase? grid, Vector4? clip)
        {
            var footprint = grid is { SlotBounds.Length: > 0 } ? ShelfFootprint(grid, geometry.Extent, clip) : default;
            var support = geometry.ForControl(footprint.Center);
            bool clippedWell = clip != null && support.SurfaceOffset < 0 &&
                geometry.Relief?.ContainsRecess(footprint.Center - footprint.HalfSize, footprint.Center + footprint.HalfSize) == true;
            if (clippedWell) support = support with { ShelfLift = Math.Min(geometry.ShelfLift, -support.SurfaceOffset) };
            bool onShelf = geometry.ShelfLift > 0 && grid != null &&
                (grid.InsideClipBounds == null || support.SurfaceOffset == 0 || clippedWell);
            return (support, footprint, clippedWell, onShelf);
        }

        private static (Vector2 Center, Vector2 HalfSize) ShelfFootprint(GuiElementItemSlotGridBase grid,
            (int Width, int Height) extent, Vector4? clipBox)
        {
            var slots = grid.SlotBounds;
            var min = new Vector2((float)(slots.Min(slot => slot.renderX) / extent.Width),
                (float)(slots.Min(slot => slot.renderY) / extent.Height));
            var max = new Vector2((float)(slots.Max(slot => slot.renderX + slot.OuterWidth) / extent.Width),
                (float)(slots.Max(slot => slot.renderY + slot.OuterHeight) / extent.Height));
            if (clipBox is { } clip)
            {
                min = Vector2.Max(min, new(clip.X / extent.Width, clip.Y / extent.Height));
                max = Vector2.Min(max, new(clip.Z / extent.Width, clip.W / extent.Height));
            }
            return ((min + max) / 2, (max - min) / 2);
        }

    private void DisposeShelfLayers()
    {
        foreach (var cache in new[] { shelfMesh, recessedShelfMesh, clippedWellShelfMesh, raisedShelfMesh })
            if (cache.Mesh != 0) Device.DeleteMesh(cache.Mesh);
        graphics.ReleaseShelfLayers();
    }
}
