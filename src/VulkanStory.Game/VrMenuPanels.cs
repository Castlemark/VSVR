using System.Numerics;
using Vintagestory.API.Common;
using VulkanStory.Contracts;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels : IDisposable
{
    private static readonly Vector4 MenuSkyBlue = new(169f / 255f, 215f / 255f, 242f / 255f, 1f);
    private readonly VulkanDevice Device;
    private readonly GameGraphicsAdapter graphics;
    private readonly GameInputBridge input;
    private readonly VrControllerVisuals controllerVisuals;
    private readonly VrMenuPanelCatalog catalog;
    private readonly VrPanelComposer composer;
    private readonly VulkanDevice.MenuSurface[] pointerSurfaces = new VulkanDevice.MenuSurface[2];
    private MeshCache frontEndMesh, worldMesh;
    private MeshCache controlScenarioFaceMesh;
    private readonly VulkanDevice.MenuSurface[] controlSurfaces = new VulkanDevice.MenuSurface[3];
    private XrRuntime Xr => Device.OpenXr!;

    internal VrMenuPanels(VulkanDevice device, GameGraphicsAdapter graphics, GameInputBridge input,
        ILogger logger, VrMenuPanelCatalog catalog)
    {
        Device = device;
        this.graphics = graphics;
        this.input = input;
        controllerVisuals = new(device, message => logger.Warning(message));
        this.catalog = catalog;
        composer = new(message => logger.Error(message), device);
        workspace.ProbeCoverage = ProbeDialogCoverage;
        workspace.HitSurface = HitDialogRelief;
    }

    internal void EndPointer(bool enteringGameplay)
    {
        input.EndMenuPointer(enteringGameplay);
        ResetStockControlMotion();
        frontEndRaised = worldRaised = null;
        menuRay = null;
    }

    private Visuals PrepareVisuals(VrMenuPanelGeometry geometry, int texture, bool overlay, bool interactive)
    {
        TrimControlMeshes();
        ref var mesh = ref (overlay ? ref worldMesh : ref frontEndMesh);
        VulkanDevice.MenuSurface panel = new(GetMesh(ref mesh, geometry, thickness: PanelThickness), texture, geometry.PanelTransform,
            Opaque: !overlay, Premultiplied: overlay);
        panel = ApplyRestingPanelRelief(panel, geometry);
        ReadOnlySpan<VulkanDevice.MenuSurface> layers = default;
        if (!overlay && controlSeparated)
        {
            var (control, foreground) = graphics.ControlImages;
            controlSurfaces[0] = panel;
            bool raisedLast = interactive && !frontEndControlPose.PreserveForeground;
            VulkanDevice.MenuSurface layer = new(panel.Mesh, control, panel.Model, Premultiplied: true);
            controlSurfaces[raisedLast ? 2 : 1] = interactive && frontEndRaised is { } raised
                ? BuildControlSurface(layer, raised.Face)
                : layer;
            controlSurfaces[raisedLast ? 1 : 2] = new(panel.Mesh, foreground, geometry.PanelTransform, Premultiplied: true);
            layers = controlSurfaces;
        }
        if (!interactive) return new(geometry.Anchor, panel, [], [], layers);
        var controllers = controllerVisuals.Build(Xr.SampleMenuControllers(), geometry.Anchor);
        var head = (Xr.MenuEye(0).Position + Xr.MenuEye(1).Position) * .5f;
        int pointers = BuildMenuPointerSurfaces(pointerSurfaces, geometry, geometry.ToLocal(head), frontEndRaised);
        return new(geometry.Anchor, panel, controllers, pointerSurfaces.AsSpan(0, pointers), layers);
    }

    private Visuals PrepareWorldVisuals(VrMenuPanelGeometry geometry, ReadOnlySpan<VulkanDevice.MenuSurface> panels,
        int mapReferenceMesh)
    {
        var controllers = controllerVisuals.Build(Xr.SampleMenuControllers(), geometry.Anchor);
        var head = (Xr.MenuEye(0).Position + Xr.MenuEye(1).Position) * .5f;
        int pointers = BuildMenuPointerSurfaces(pointerSurfaces, geometry, geometry.ToLocal(head), worldRaised);
        return new(geometry.Anchor, default, controllers, pointerSurfaces.AsSpan(0, pointers), panels, mapReferenceMesh);
    }

    private int GetMesh(ref MeshCache cache, VrMenuPanelGeometry geometry, VrControlDepth depth = VrControlDepth.Flat,
        bool onShelf = false, float thickness = 0, Vector4? panelBounds = null, Vector2? mapPhase = null,
        int mapSegments = VrPanelRelief.MapSegments)
    {
        var key = (geometry.Shape, geometry.Width, geometry.Height, geometry.Extent,
            geometry.Shape == VrMenuPanelShape.Cylinder ? geometry.CurveRadius : 0, depth, onShelf,
            geometry.Relief, geometry.SurfaceOffset, onShelf ? geometry.ShelfLift : 0, thickness, panelBounds, mapPhase, mapSegments);
        if (cache.Mesh != 0 && cache.Key == key) return cache.Mesh;
        if (geometry.Relief != null || thickness > 0)
        {
            (float[] X, float[] Y)? cuts = null;
            var data = (geometry.Relief ?? VrPanelRelief.Empty).Mesh(geometry, depth, onShelf,
                thickness, panelBounds, mapPhase, mapSegments,
                mapPhase == new Vector2(.5f) ? (xs, ys) => cuts = (xs, ys) : null);
            return ReplaceMesh(data, ref cache, cuts);
        }
        int strips = geometry.MeshStrips;
        int vertices = (strips + 1) * 2;
        var xyz = new float[vertices * 3];
        var uv = new float[vertices * 2];
        var rgba = new byte[vertices * 4];
        var indices = new int[strips * 6];
        Array.Fill(rgba, byte.MaxValue);
        for (int strip = 0; strip <= strips; strip++)
        {
            float u = strip / (float)strips;
            int bottom = strip * 2, top = bottom + 1;
            var low = geometry.ControlPoint(u, 1, depth, onShelf);
            var high = geometry.ControlPoint(u, 0, depth, onShelf);
            (xyz[bottom * 3], xyz[bottom * 3 + 1], xyz[bottom * 3 + 2]) = (low.X, low.Y, low.Z);
            (xyz[top * 3], xyz[top * 3 + 1], xyz[top * 3 + 2]) = (high.X, high.Y, high.Z);
            uv[bottom * 2] = uv[top * 2] = u;
            uv[top * 2 + 1] = 1;
            if (strip == strips) continue;
            int i = strip * 6;
            indices[i] = bottom;
            indices[i + 1] = bottom + 2;
            indices[i + 2] = top;
            indices[i + 3] = bottom + 2;
            indices[i + 4] = top + 2;
            indices[i + 5] = top;
        }
        return ReplaceMesh(new MeshUploadData
        {
            VerticesCount = vertices, IndicesCount = indices.Length, xyz = xyz, Uv = uv, Rgba = rgba, Indices = indices,
        }, ref cache);

        int ReplaceMesh(MeshUploadData data, ref MeshCache slot, (float[] X, float[] Y)? cuts = null)
        {
            int next = Device.CreateMesh(data, staticDraw: true);
            if (slot.Mesh != 0) Device.DeleteMesh(slot.Mesh);
            slot = new(next, key, cuts);
            return next;
        }
    }

    private (Vector3 Position, Quaternion Heading) ResolveAnchor(VrMenuPanelLayout layout, ref OpenAnchor? saved)
    {
        if (layout.Anchor == VrMenuPanelAnchor.RuntimeMenu) return Xr.MenuAnchor;
        if (saved is { } existing && existing.LocalRotation == Xr.LocalToAnchorRotation) return existing.Pose;
        var left = Xr.MenuEye(0);
        var right = Xr.MenuEye(1);
        var forward = Vector3.Transform(-Vector3.UnitZ, Quaternion.Slerp(left.Orientation, right.Orientation, .5f));
        float yaw = forward.X * forward.X + forward.Z * forward.Z > 1e-6f
            ? MathF.Atan2(-forward.X, -forward.Z) : 0;
        var pose = ((left.Position + right.Position) * .5f, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
        saved = new(Xr.LocalToAnchorRotation, pose);
        return pose;
    }

    public void Dispose()
    {
        ReleaseMapElevation();
        controllerVisuals.Dispose();
        if (gameplayCrosshairQuad != 0) Device.DeleteMesh(gameplayCrosshairQuad);
        if (frontEndMesh.Mesh != 0) Device.DeleteMesh(frontEndMesh.Mesh);
        if (worldMesh.Mesh != 0) Device.DeleteMesh(worldMesh.Mesh);
        if (controlScenarioFaceMesh.Mesh != 0) Device.DeleteMesh(controlScenarioFaceMesh.Mesh);
        if (menuPointerMesh != 0) Device.DeleteMesh(menuPointerMesh);
        if (menuPointerMarkerMesh != 0) Device.DeleteMesh(menuPointerMarkerMesh);
        if (menuPointerTexture != 0) Device.DeleteTexture(menuPointerTexture);
        if (mapIconMesh != 0) Device.DeleteMesh(mapIconMesh);
        graphics.ReleaseWorldDialogCapture();
        ReleaseGameplayHud();
        DisposeShelfLayers();
        ReleaseControlMeshes();
        graphics.ReleaseStockControlLayers();
        DisposePanelRelief();
        graphics.ReleaseControlCapture();
    }

    private readonly record struct MeshCache(int Mesh,
        (VrMenuPanelShape Shape, float Width, float Height, (int Width, int Height) Extent, float Radius, VrControlDepth Depth,
            bool OnShelf, VrPanelRelief? Relief, float SurfaceOffset, float ShelfLift, float Thickness, Vector4? PanelBounds,
            Vector2? MapPhase, int MapSegments) Key, (float[] X, float[] Y)? MapCuts = null);
    private readonly record struct OpenAnchor(Quaternion LocalRotation, (Vector3 Position, Quaternion Heading) Pose);
    internal readonly ref struct Visuals((Vector3 Position, Quaternion Heading) anchor,
        VulkanDevice.MenuSurface panel, ReadOnlySpan<VulkanDevice.MenuSurface> controllers,
        ReadOnlySpan<VulkanDevice.MenuSurface> pointer, ReadOnlySpan<VulkanDevice.MenuSurface> panels = default,
        int mapReferenceMesh = 0)
    {
        internal (Vector3 Position, Quaternion Heading) Anchor { get; } = anchor;
        internal VulkanDevice.MenuSurface Panel { get; } = panel;
        internal ReadOnlySpan<VulkanDevice.MenuSurface> Panels { get; } = panels;
        internal ReadOnlySpan<VulkanDevice.MenuSurface> Controllers { get; } = controllers;
        internal ReadOnlySpan<VulkanDevice.MenuSurface> Pointer { get; } = pointer;
        internal int MapReferenceMesh { get; } = mapReferenceMesh;
    }
}
