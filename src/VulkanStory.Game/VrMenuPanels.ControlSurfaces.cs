using System.Numerics;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    internal readonly record struct ControlFace(VrMenuPanelGeometry Geometry, ControlPose Pose, bool Shelf = false,
        float? ShelfLift = null)
    {
        internal VrMenuPanelGeometry MeshGeometry => Shelf && ShelfLift is { } lift ? Geometry with { ShelfLift = lift } : Geometry;
        internal VrMenuPanelGeometry Support => MeshGeometry.ForControl(Pose.Pivot);
        internal Matrix4x4 Model(Matrix4x4 panelModel) => Pose.Transform(MeshGeometry, Shelf) * panelModel;
    }

    private readonly Dictionary<ControlMeshKey, int> controlMeshes = [];
    private readonly record struct ControlMeshKey(VrMenuPanelShape Shape, float Width, float Height, float Radius,
        (int Width, int Height) Extent, float SurfaceOffset, float ShelfLift, VrPanelRelief? Relief, VrControlDepth Depth,
        Vector2 Pivot, Vector2 HalfSize);

    private VulkanDevice.MenuSurface BuildControlSurface(VulkanDevice.MenuSurface surface, ControlFace face)
    {
        var support = face.Support;
        var pose = face.Pose;
        var key = new ControlMeshKey(support.Shape, support.Width, support.Height,
            support.Shape == VrMenuPanelShape.Cylinder ? support.CurveRadius : 0, support.Extent,
            support.SurfaceOffset, face.Shelf ? support.ShelfLift : 0, face.Geometry.Relief, pose.Depth, pose.Pivot, pose.HalfSize);
        if (!controlMeshes.TryGetValue(key, out int mesh))
        {
            mesh = Device.CreateMesh(VrReliefMesh.Control(face.MeshGeometry, pose.Depth, face.Shelf, pose.Pivot, pose.HalfSize),
                staticDraw: true);
            controlMeshes.Add(key, mesh);
        }
        Matrix4x4 panelModel = surface.Model ?? Matrix4x4.Identity;
        return surface with
        {
            Mesh = mesh,
            Model = face.Model(panelModel),
            WallSupport = panelModel,
            HeightField = null,
            Shadow = pose.Shadow(surface, face.Geometry),
            ArtworkOpacityCorrection = pose.PreserveArtworkOpacity ? 0 : ControlArtworkCorrection
        };
    }

    // Queued surfaces may still refer to cached meshes until the next assembly.
    private void TrimControlMeshes()
    {
        if (controlMeshes.Count > 256) ReleaseControlMeshes();
    }

    private void ReleaseControlMeshes()
    {
        foreach (int mesh in controlMeshes.Values) Device.DeleteMesh(mesh);
        controlMeshes.Clear();
    }
}
