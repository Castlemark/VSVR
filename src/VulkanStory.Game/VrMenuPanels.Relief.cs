using System.Numerics;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private sealed class DialogRelief
    {
        internal VrPanelRelief? Layout;
        internal bool Prepared;
        internal MeshCache Mesh;
        internal MeshCache MapProbeMesh;
        internal readonly List<(Vector2 Min, Vector2 Max, float Depth)> Shelves = [];
    }

    private readonly Dictionary<GuiDialog, DialogRelief> dialogReliefs = new(ReferenceEqualityComparer.Instance);
    private VrPanelRelief? frontEndRelief;
    internal RendererSettings DepthSettings { get; set; } = new();
    private float PanelRaise => DepthSettings.VrPanelRaiseCm * .01f;
    private float PanelRecess => DepthSettings.VrPanelRecessCm * .01f;
    private float MapHeight => DepthSettings.VrMapRelief ? DepthSettings.VrMapHeightCm * .01f : 0;
    private float PanelThickness => DepthSettings.VrPanelThicknessCm * .01f;
    private bool UsesWorldRelief => worldControlDepthEnabled || MapHeight > 0 || PanelThickness > 0;

    private VrMenuPanelGeometry WithPanelRelief(GuiDialog dialog, VrMenuPanelGeometry geometry) =>
        UsesWorldRelief && dialogReliefs.TryGetValue(dialog, out var relief)
            ? geometry with { Relief = relief.Layout, ShelfLift = worldControlDepthEnabled ? PanelRaise : 0 } : geometry;

    private VrMenuPanelGeometry ResolveDialogRelief(GuiDialog dialog, VrMenuPanelGeometry geometry)
    {
        if (!UsesWorldRelief) return geometry;
        if (!dialogReliefs.TryGetValue(dialog, out var relief))
            dialogReliefs.Add(dialog, relief = new());
        if (!relief.Prepared)
        {
            relief.Layout = VrPanelRelief.Capture(relief.Layout, dialog.Composers.Values, geometry.Extent,
                worldControlDepthEnabled ? PanelRaise : 0, worldControlDepthEnabled ? PanelRecess : 0,
                mapHeight: MapHeight > 0, titleThickness: PanelThickness > 0);
            relief.Prepared = true;
        }
        return WithPanelRelief(dialog, geometry);
    }

    private (Vector3 Position, Vector2 Uv)? HitDialogRelief(GuiDialog dialog, VrMenuPanelGeometry panel,
        Vector3 origin, Vector3 direction)
    {
        panel = WithPanelRelief(dialog, panel);
        var best = panel.Hit(origin, direction);
        if (!worldControlDepthEnabled || !dialogReliefs.TryGetValue(dialog, out var relief)) return best;
        float distance = best is { } hit ? Vector3.DistanceSquared(origin, hit.Position) : float.PositiveInfinity;
        foreach (var (min, max, depth) in relief.Shelves)
        {
            if (panel.HitAtDepth(origin, direction, depth) is not { } shelf ||
                shelf.Uv.X < min.X || shelf.Uv.X > max.X || shelf.Uv.Y < min.Y || shelf.Uv.Y > max.Y) continue;
            float candidate = Vector3.DistanceSquared(origin, shelf.Position);
            if (candidate < distance) (best, distance) = (shelf, candidate);
        }
        return best;
    }

    private void PrunePanelRelief()
    {
        foreach (var (dialog, relief) in dialogReliefs)
        {
            if (UsesWorldRelief && capturedDialogs.ContainsKey(dialog)) continue;
            ReleaseReliefMeshes(relief);
            dialogReliefs.Remove(dialog);
        }
    }

    private void DisposePanelRelief()
    {
        foreach (var relief in dialogReliefs.Values)
            ReleaseReliefMeshes(relief);
        dialogReliefs.Clear();
    }

    private void ReleaseReliefMeshes(DialogRelief relief)
    {
        if (relief.Mesh.Mesh != 0) Device.DeleteMesh(relief.Mesh.Mesh);
        if (relief.MapProbeMesh.Mesh != 0) Device.DeleteMesh(relief.MapProbeMesh.Mesh);
    }

    private static VulkanDevice.MenuShadow SurfaceShadow(VulkanDevice.MenuSurface surface, VrMenuPanelGeometry geometry,
        Vector2 center, Vector2 halfSize, float opacity, bool outsideOnly = false, bool maskReceiver = false) =>
        new(surface.Mesh, surface.Model, new(center.X, 1 - center.Y - (outsideOnly ? 0 : .004f), halfSize.X, halfSize.Y),
            opacity, geometry.Width / geometry.Height, outsideOnly, maskReceiver && surface.Premultiplied ? surface.Texture : 0);

    private VulkanDevice.MenuSurface ApplyRestingPanelRelief(VulkanDevice.MenuSurface surface, VrMenuPanelGeometry geometry) =>
        surface with
        {
            SurfaceShadows = ReliefShadows(surface, geometry),
            ArtworkOpacityCorrection = surface.Premultiplied &&
                geometry.Relief is ({ Raise: > 0 } or { Recess: > 0 } or { MapRect: not null }) ? ControlArtworkCorrection : 0
        };

    private static VulkanDevice.MenuShadow[]? ReliefShadows(VulkanDevice.MenuSurface surface, VrMenuPanelGeometry geometry)
    {
        if (geometry.Relief is not { Raise: > 0 } layout) return null;
        List<VulkanDevice.MenuShadow>? shadows = null;
        foreach (var region in layout.Regions)
        {
            if (!region.Raised) continue;
            var (min, max) = (new Vector2(region.Rect.X, region.Rect.Y), new Vector2(region.Rect.Z, region.Rect.W));
            (shadows ??= []).Add(SurfaceShadow(surface, geometry, (min + max) / 2, (max - min) / 2, .22f,
                outsideOnly: true, maskReceiver: true));
        }
        return shadows?.ToArray();
    }
}
