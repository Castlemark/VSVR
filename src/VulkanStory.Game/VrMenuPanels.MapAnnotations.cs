using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.GameContent;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private sealed class MapAnnotations
    {
        internal readonly List<VrMapAnnotationCapture.Icon> Icons = [];
        internal int TooltipImage;
        internal Vector2 TooltipPivot;
        internal Vector4? TooltipBounds;
    }

    private readonly Dictionary<GuiDialog, MapAnnotations> mapAnnotations = new();
    private int mapIconMesh;

    internal bool HasMapAnnotationsForHarness(ReadOnlySpan<VulkanDevice.MenuSurface> surfaces)
    {
        bool pin = false, tooltip = false;
        foreach (var surface in surfaces)
        {
            if (mapIconMesh == 0 || surface.Mesh != mapIconMesh || surface.HeightField != null) continue;
            pin |= surface.StraightAlphaTint.HasValue;
            tooltip |= !surface.WritePanelDepth;
        }
        return pin && tooltip;
    }

    private void RenderMapAnnotations(GuiDialog dialog, ICoreClientAPI? api, Action render)
    {
        if (api == null || dialog is not GuiDialogWorldMap || !capturedMapViews.ContainsKey(dialog))
        {
            render();
            return;
        }

        var annotations = new MapAnnotations();
        mapAnnotations.Add(dialog, annotations);
        var hover = dialog.Composers.Values
            .Select(c => c.GetElement("hoverText")).OfType<GuiElementHoverText>().FirstOrDefault();
        VrMapAnnotationCapture.Render(render, annotations.Icons.Add, hover, BeginTooltip, bounds => annotations.TooltipBounds = bounds);

        Action BeginTooltip()
        {
            if (!graphics.CanSplitShelfLayers)
                throw new XrCompositionException("No capture target is available for the map tooltip.");
            var extent = workspace.Extent;
            int previous = graphics.Stated.UiImageFramebuffer;
            var viewport = graphics.Stated.Viewport;
            var scissor = graphics.Stated.Scissor;
            bool scissorEnabled = graphics.Stated.ScissorEnabled;
            var target = graphics.TakeShelfLayer(extent);
            graphics.BindShelfLayer(target, previous);
            annotations.TooltipImage = target.ColorTextureIds[0];
            annotations.TooltipPivot = Vector2.Clamp(
                new Vector2(api.Input.MouseX, api.Input.MouseY) / new Vector2(extent.Width, extent.Height),
                Vector2.Zero, Vector2.One);
            return () =>
            {
                graphics.SelectWorldDialogFramebuffer(previous);
                graphics.Stated.Viewport = viewport;
                graphics.Stated.Scissor = scissor;
                graphics.Stated.ScissorEnabled = scissorEnabled;
            };
        }
    }

    private void AddMapAnnotations(GuiDialog dialog, VrMenuPanelGeometry geometry, VulkanDevice.MenuSurface surface)
    {
        if (!mapAnnotations.TryGetValue(dialog, out var annotations) || geometry.Relief?.MapRect is not { } rect) return;
        if (annotations.Icons.Count == 0 && annotations.TooltipImage == 0) return;
        if (mapIconMesh == 0)
            mapIconMesh = Device.CreateMesh(new MeshUploadData
            {
                VerticesCount = 4, IndicesCount = 6,
                xyz = [-1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0],
                Uv = [0, 0, 1, 0, 1, 1, 0, 1],
                Rgba = Enumerable.Repeat(byte.MaxValue, 16).ToArray(),
                Indices = [0, 1, 2, 0, 2, 3]
            }, staticDraw: true);

        var panel = surface.Model ?? Matrix4x4.Identity;
        var extent = new Vector2(geometry.Extent.Width, geometry.Extent.Height);
        var min = new Vector2(rect.X, rect.Y);
        var max = new Vector2(rect.Z, rect.W);
        foreach (var icon in annotations.Icons)
        {
            var raster = new Vector2(icon.RasterModel.M41, icon.RasterModel.M42);
            var pivot = raster / extent;
            // Pinned stock waypoints already clamp their anchor inside the viewport.
            if (Vector2.Clamp(pivot, min, max) != pivot) continue;
            var origin = geometry.ControlPoint(pivot.X, pivot.Y, VrControlDepth.Flat);
            var normal = geometry.InwardNormal(origin + geometry.Offset);
            float elevation = surface.HeightField is { } field && mapElevations[dialog].Uploaded is { } pixels
                ? MapPinElevation(pixels, field, (pivot - min) / (max - min)) : 0;
            const float stemLength = .026f, embed = .008f;
            var foot = origin + normal * (elevation - embed);
            var head = origin + normal * (elevation + stemLength);
            if (menuPointerMesh == 0) UploadMenuPointerMeshes();
            var stem = Matrix4x4.CreateScale(1, 1, stemLength + embed) * Tangent(normal, foot);
            dialogSurfaces.Add(new(menuPointerMesh, menuPointerTexture, stem * panel, Opaque: true, PanelDepth: true));

            var iconModel = icon.RasterModel with { M41 = 0, M42 = 0, M43 = 0 };
            var badge = iconModel * Matrix4x4.CreateScale(geometry.Width / extent.X, -geometry.Height / extent.Y, 1) *
                Tangent(normal, head);
            dialogSurfaces.Add(new(mapIconMesh, icon.Image, badge * panel, Premultiplied: true, PanelDepth: true,
                StraightAlphaTint: icon.Color));
        }

        if (annotations.TooltipImage == 0) return;
        var anchor = annotations.TooltipPivot;
        var point = geometry.SurfacePoint(anchor.X, anchor.Y);
        var facing = geometry.InwardNormal(point + geometry.Offset);
        float tooltipLift = .02f;
        if (annotations.TooltipBounds is { } bounds && surface.HeightField is { } visibleField &&
            mapElevations[dialog] is { Uploaded: { } heights } image)
        {
            var area = bounds / new Vector4(extent.X, extent.Y, extent.X, extent.Y);
            if (image.TooltipPeak is not { } peak || peak.Field != visibleField || peak.Mesh != surface.Mesh || peak.Area != area)
            {
                var cuts = dialogReliefs[dialog].Mesh.MapCuts
                    ?? throw new InvalidOperationException("The displaced map mesh has no recorded grid cuts.");
                image.TooltipPeak = peak = (visibleField, surface.Mesh, area,
                    MapVisiblePeak(heights, visibleField, rect, cuts.X, cuts.Y, area));
            }
            tooltipLift += peak.Height;
        }
        var tangent = Tangent(facing, point + facing * tooltipLift);
        var tooltip = Matrix4x4.CreateScale(geometry.Width * .5f, geometry.Height * .5f, 1) *
            Matrix4x4.CreateTranslation((.5f - anchor.X) * geometry.Width, (anchor.Y - .5f) * geometry.Height, 0) *
            tangent * panel;
        dialogTextures.Add(annotations.TooltipImage);
        dialogSurfaces.Add(new(mapIconMesh, annotations.TooltipImage, tooltip, Premultiplied: true, WritePanelDepth: false));

        static Matrix4x4 Tangent(Vector3 normal, Vector3 origin)
        {
            var right = Vector3.Cross(Vector3.UnitY, normal);
            return new(right.X, right.Y, right.Z, 0, 0, 1, 0, 0, normal.X, normal.Y, normal.Z, 0,
                origin.X, origin.Y, origin.Z, 1);
        }
    }

    internal static float MapVisiblePeak(ReadOnlySpan<byte> pixels, VulkanDevice.MenuHeightField field, Vector4 rect,
        ReadOnlySpan<float> columns, ReadOnlySpan<float> rows, Vector4 footprint)
    {
        var bounds = field.ProbeTextureBounds ?? new Vector4(0, 0, 1, 1);
        var mapMin = new Vector2(rect.X, rect.Y);
        var mapSize = new Vector2(rect.Z, rect.W) - mapMin;
        var min = Vector2.Max(Vector2.Zero, (new Vector2(footprint.X, footprint.Y) - mapMin) / mapSize);
        var max = Vector2.Min(Vector2.One, (new Vector2(footprint.Z, footprint.W) - mapMin) / mapSize);
        if (min.X >= max.X || min.Y >= max.Y) return 0;

        float peak = float.NegativeInfinity;
        Span<float> visibleColumns = stackalloc float[columns.Length];
        int count = 0;
        foreach (float x in columns)
            if (x >= rect.X && x <= rect.Z)
                visibleColumns[count++] = Shift(x, rect.X, rect.Z, field.ProbeGridShift.X, field.ProbeGridSegments);
        for (int j = 1; j < rows.Length; j++)
        {
            if (rows[j - 1] < rect.Y || rows[j] > rect.W) continue;
            float top = Shift(rows[j - 1], rect.Y, rect.W, -field.ProbeGridShift.Y, field.ProbeGridSegments);
            float bottom = Shift(rows[j], rect.Y, rect.W, -field.ProbeGridShift.Y, field.ProbeGridSegments);
            if (bottom <= min.Y || top >= max.Y || bottom <= top) continue;
            float t = Math.Max(0, (min.Y - top) / (bottom - top));
            float b = Math.Min(1, (max.Y - top) / (bottom - top));
            for (int i = 1; i < count; i++)
            {
                float left = visibleColumns[i - 1], right = visibleColumns[i];
                if (right <= min.X || left >= max.X || right <= left) continue;
                float l = Math.Max(0, (min.X - left) / (right - left));
                float r = Math.Min(1, (max.X - left) / (right - left));
                float tl = MapVertexHeight(pixels, bounds, left, top), tr = MapVertexHeight(pixels, bounds, right, top);
                float bl = MapVertexHeight(pixels, bounds, left, bottom), br = MapVertexHeight(pixels, bounds, right, bottom);
                peak = Math.Max(peak, ClippedCellPeak(l, t, r, b, tl, tr, bl, br));
            }
        }
        return float.IsNegativeInfinity(peak) ? 0 : peak * field.Height;

        static float Shift(float cut, float min, float max, float shift, int segments)
        {
            float u = (cut - min) / (max - min);
            float cell = u * segments;
            return MathF.Abs(cell - MathF.Floor(cell) - .5f) < .001f ? u + shift : u;
        }

        static float ClippedCellPeak(float l, float t, float r, float b, float tl, float tr, float bl, float br)
        {
            float peak = Math.Max(Math.Max(At(l, t), At(r, t)), Math.Max(At(l, b), At(r, b)));
            // The clipped rectangle may cross the diagonal shared by the two mesh triangles.
            float start = Math.Max(l, t), end = Math.Min(r, b);
            return start <= end ? Math.Max(peak, Math.Max(float.Lerp(tl, br, start), float.Lerp(tl, br, end))) : peak;

            float At(float x, float y) => tl * (1 - Math.Max(x, y)) + br * Math.Min(x, y) +
                (x > y ? tr : bl) * MathF.Abs(x - y);
        }
    }

    private static Vector2 MapPhase(VulkanDevice.MenuHeightField field) =>
        new(field.ProbeGridShift.X * field.ProbeGridSegments + .5f,
            .5f - field.ProbeGridShift.Y * field.ProbeGridSegments);

    internal static float MapPinElevation(ReadOnlySpan<byte> pixels, VulkanDevice.MenuHeightField field, Vector2 mapUv)
    {
        var bounds = field.ProbeTextureBounds ?? new Vector4(0, 0, 1, 1);
        int segments = field.ProbeGridSegments;
        var phase = MapPhase(field);
        var (left, right, tx) = Cell(mapUv.X, phase.X, segments);
        var (top, bottom, ty) = Cell(mapUv.Y, phase.Y, segments);
        float a = MapVertexHeight(pixels, bounds, left, top);
        float b = MapVertexHeight(pixels, bounds, right, bottom);
        // The map mesh splits its quads along the top-left/bottom-right diagonal.
        float c = tx > ty ? MapVertexHeight(pixels, bounds, right, top) : MapVertexHeight(pixels, bounds, left, bottom);
        return (a * (1 - Math.Max(tx, ty)) + b * Math.Min(tx, ty) + c * MathF.Abs(tx - ty)) * field.Height;

        static (float Min, float Max, float Fraction) Cell(float u, float phase, int segments)
        {
            float cell = MathF.Floor(u * segments - phase) + phase;
            float min = Math.Clamp(cell / segments, 0, 1), max = Math.Clamp((cell + 1) / segments, 0, 1);
            return (min, max, max > min ? Math.Clamp((u - min) / (max - min), 0, 1) : 0);
        }

    }

    private static float MapVertexHeight(ReadOnlySpan<byte> rgba, Vector4 bounds, float u, float v)
    {
        float edge = Math.Min(Math.Min(u, 1 - u), Math.Min(v, 1 - v));
        if (edge <= 0) return 0;
        const int n = ElevationSamples;
        float x = Math.Clamp(float.Lerp(bounds.X, bounds.Z, u) * n - .5f, 0, n - 1);
        float y = Math.Clamp(float.Lerp(bounds.W, bounds.Y, v) * n - .5f, 0, n - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, n - 1), y1 = Math.Min(y0 + 1, n - 1);
        float a = float.Lerp(Offset(rgba, x0, y0), Offset(rgba, x1, y0), x - x0);
        float b = float.Lerp(Offset(rgba, x0, y1), Offset(rgba, x1, y1), x - x0);
        float t = Math.Min(edge / VulkanDevice.MapEdgeFade, 1);
        return float.Lerp(a, b, y - y0) / 255 * (t * t * (3 - 2 * t));
        static int Offset(ReadOnlySpan<byte> rgba, int i, int j)
        {
            int index = (j * ElevationSamples + i) * 4;
            return rgba[index] - rgba[index + 1];
        }
    }
}
