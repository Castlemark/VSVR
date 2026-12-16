using System.Numerics;
using VulkanStory.Contracts;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private GameInputBridge.MenuRay? menuRay;
    private int menuPointerMesh, menuPointerMarkerMesh, menuPointerTexture;
    private void SampleMenuPointer(GameInputBridge.MenuTarget target, VrMenuPanelGeometry panel, float delta = 0)
    {
        var actions = input.CapturingBinding ? null : input.Actions;
        var scroll = actions?.Axis(VrCommands.Scroll) ?? default;
        menuRay = UpdateMenuPointer(target, input.PointerAim is { } pose ? (pose.Position, pose.Orientation) : null,
            panel, input.Tracking.PrimaryHand.TriggerOrSelect,
            scroll: scroll.Phase == GameInputBridge.ActionPhase.Cancelled ? null : scroll.Value?.Y,
            delta: delta, mapped: actions);
    }

    private int BuildMenuPointerSurfaces(Span<VulkanDevice.MenuSurface> surfaces, VrMenuPanelGeometry geometry,
        Vector3 localHead, RaisedControl? control)
    {
        var sample = menuRay;
        if (sample == null && HasWorldPanel && GameRenderSession.SimulatedUiComparison(Xr))
        {
            // Render a fixed controller aim without dispatching clicks or hover events.
            var origin = localHead + new Vector3(.22f, -.24f, -.25f);
            var aimPoint = geometry.SurfacePoint(.5f, .5f);
            sample = new GameInputBridge.MenuRay(origin, Vector3.Normalize(aimPoint - origin), aimPoint,
                new Vector2(.5f), FlatHit: aimPoint);
        }
        if (sample is not { } ray) return 0;
        int count = 0;
        if (menuPointerMesh == 0) UploadMenuPointerMeshes();
        var forward = ray.Direction;
        var up = MathF.Abs(forward.Y) < .98f ? Vector3.UnitY : Vector3.UnitX;
        var raised = control is { } candidate && ReferenceEquals(ray.Dialog, candidate.Dialog) &&
            (!candidate.Pose.PreserveForeground || ray.PanelUv is not { } uv ||
             ReferenceEquals(VrControlCapture.TopAt(candidate.Owner, MenuGuiPointer.RasterPoint(uv, geometry.Extent)), candidate.Widget))
            ? HitRaised(candidate, geometry, ray.Origin, forward) : null;
        var endpoint = raised?.Position ?? ray.FlatHit;
        float length = endpoint is { } hit ? Vector3.Distance(hit, ray.Origin) : 2.5f;
        if (length > 0)
        {
            // Scaling only the axis spreads the opacity fade over the entire hit distance.
            var model = Matrix4x4.CreateScale(1, 1, length) *
                Matrix4x4.CreateWorld(ray.Origin, -forward, up);
            surfaces[count++] = new(menuPointerMesh, menuPointerTexture, model, BlendVertexAlpha: true);
        }
        if (endpoint is { } marker)
        {
            var normal = raised?.Normal ?? (ray.Dialog is { } dialog && workspace.GeometryFor(dialog) is { } animated
                ? Vector3.TransformNormal(animated.InwardNormal(Vector3.Transform(marker, animated.TransformFrom(geometry))),
                    geometry.TransformFrom(animated))
                : geometry.InwardNormal(marker));
            var toHead = localHead - marker;
            float distance = toHead.Length();
            if (distance <= .001f) return count;
            var facing = toHead / distance;
            float radius = distance * XrRuntime.MenuMarkerAngularRadiusTangent;
            var markerUp = MathF.Abs(facing.Y) < .98f ? Vector3.UnitY : Vector3.UnitX;
            float facingNormal = Vector3.Dot(facing, normal);
            float depthBias = .003f + radius * MathF.Sqrt(MathF.Max(0, 1 - facingNormal * facingNormal));
            var model = Matrix4x4.CreateScale(radius) *
                Matrix4x4.CreateWorld(marker + normal * depthBias, -facing, markerUp);
            surfaces[count++] = new(menuPointerMarkerMesh, menuPointerTexture, model);
        }
        return count;
    }

    private unsafe void UploadMenuPointerMeshes()
    {
        uint white = uint.MaxValue;
        menuPointerTexture = Device.CreateTexture2DRaw(1, 1, 0x1908, (nint)(&white), 4, false);
        try
        {
            menuPointerMesh = Device.CreateMesh(BuildMenuPointerMesh(marker: false), staticDraw: true);
            menuPointerMarkerMesh = Device.CreateMesh(BuildMenuPointerMesh(marker: true), staticDraw: true);
        }
        catch
        {
            if (menuPointerMesh != 0) Device.DeleteMesh(menuPointerMesh);
            Device.DeleteTexture(menuPointerTexture);
            menuPointerMesh = menuPointerTexture = 0;
            throw;
        }
    }

    private static MeshUploadData BuildMenuPointerMesh(bool marker)
    {
        const int sides = 24;
        int vertices = sides * (marker ? 3 : 2) + (marker ? 1 : 0);
        var xyz = new float[vertices * 3];
        var rgba = new byte[vertices * 4];
        var indices = new int[sides * (marker ? 9 : 6)];
        (byte R, byte G, byte B) beam = (83, 151, 181);
        int index = 0;
        for (int i = 0; i < sides; i++)
        {
            float angle = i * (2 * MathF.PI / sides);
            float x = MathF.Cos(angle), y = MathF.Sin(angle);
            int next = (i + 1) % sides;
            if (marker)
            {
                var rim = VulkanDevice.OpenXrMarkerRim;
                var core = VulkanDevice.OpenXrMarkerCore;
                Vertex(i, 1f, 0, rim);
                Vertex(i + sides, .7f, 0, rim);
                Vertex(i + sides * 2, .7f, 0, core);
                Vertex(vertices - 1, 0, 0, core);
                Triangle(i, next, next + sides);
                Triangle(i, next + sides, i + sides);
                Triangle(vertices - 1, i + sides * 2, next + sides * 2);
            }
            else
            {
                const float beamRadius = .0014f;
                Vertex(i, beamRadius, 0, beam);
                Vertex(i + sides, beamRadius, 1, beam, alpha: 0);
                Triangle(i, next, next + sides);
                Triangle(i, next + sides, i + sides);
            }

            void Vertex(int id, float radius, float z, (byte R, byte G, byte B) color, byte alpha = 255)
            {
                (xyz[id * 3], xyz[id * 3 + 1], xyz[id * 3 + 2]) = (x * radius, y * radius, z);
                (rgba[id * 4], rgba[id * 4 + 1], rgba[id * 4 + 2], rgba[id * 4 + 3]) =
                    (color.R, color.G, color.B, alpha);
            }
        }

        void Triangle(int a, int b, int c)
        {
            indices[index++] = a;
            indices[index++] = b;
            indices[index++] = c;
        }

        return new MeshUploadData
        {
            VerticesCount = vertices, IndicesCount = indices.Length, xyz = xyz, Uv = new float[vertices * 2],
            Rgba = rgba, Indices = indices,
        };
    }
}
