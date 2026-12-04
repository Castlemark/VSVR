using System.Numerics;
using VulkanStory.Contracts;

namespace VulkanStory.Game;

internal sealed class VrReliefMesh
{
    private readonly List<float> positions = [], coordinates = [];
    private readonly List<int> indices = [];
    private readonly List<byte> colors = [];

    internal readonly record struct FaceStrip(float Left, float Right, Vector3 TopLeft, Vector3 TopRight,
        Vector3 BottomLeft, Vector3 BottomRight);

    internal static FaceStrip ControlStrip(VrMenuPanelGeometry support, VrControlDepth depth, bool shelf, int index)
    {
        float left = index / (float)support.MeshStrips, right = (index + 1) / (float)support.MeshStrips;
        return new(left, right, Point(left, 0), Point(right, 0), Point(left, 1), Point(right, 1));

        Vector3 Point(float u, float v) => support.ControlPoint(u, v, depth, onShelf: shelf);
    }

    internal static MeshUploadData Control(VrMenuPanelGeometry panel, VrControlDepth depth,
        bool shelf, Vector2 center, Vector2 halfSize)
    {
        var mesh = new VrReliefMesh();
        var support = panel.ForControl(center);
        int strips = support.MeshStrips;
        Vector2 min = Vector2.Clamp(center - halfSize, Vector2.Zero, Vector2.One);
        Vector2 max = Vector2.Clamp(center + halfSize, Vector2.Zero, Vector2.One);
        if (min.X < max.X && min.Y < max.Y)
        {
            Wall(min, new(max.X, min.Y), Vector2.UnitY);
            Wall(new(min.X, max.Y), max, -Vector2.UnitY);
            Wall(min, new(min.X, max.Y), Vector2.UnitX);
            Wall(new(max.X, min.Y), max, -Vector2.UnitX);
        }

        // Keep the full face: stock controls may paint outside their bounds (e.g. open dropdowns).
        for (int i = 0; i < strips; i++)
        {
            var face = ControlStrip(support, depth, shelf, i);
            mesh.Face(new(face.Left, 0), new(face.Right, 1),
                face.TopLeft, face.TopRight, face.BottomLeft, face.BottomRight, byte.MaxValue);
        }
        return mesh.Build();

        void Wall(Vector2 a, Vector2 b, Vector2 inside)
        {
            bool vertical = a.X == b.X;
            float start = vertical ? a.Y : a.X, end = vertical ? b.Y : b.X;
            var cuts = panel.Relief?.WallCuts(a, b) ?? [];
            int cut = 0, strip = (int)(start * strips) + 1;
            float? previousDepth = null;
            while (start < end)
            {
                float nextCut = cut < cuts.Length ? cuts[cut] : end;
                float stripEdge = vertical ? end : strip / (float)strips;
                float next = Math.Min(end, Math.Min(nextCut, stripEdge));
                if (next == nextCut) cut++;
                if (next == stripEdge) strip++;
                if (next <= start) continue;
                Vector2 from = vertical ? new(a.X, start) : new(start, a.Y);
                Vector2 to = vertical ? new(a.X, next) : new(next, a.Y);
                // At a step, anchor to the side visible outside the control footprint.
                Vector2 sample = (from + to) * .5f - inside * .000001f;
                float baseDepth = panel.Relief?.DepthAt(sample.X, sample.Y) ?? support.SurfaceOffset;
                Vector3 baseFrom = OnStrip(from, false, baseDepth), faceFrom = OnStrip(from, true);
                if (previousDepth is { } before && before != baseDepth)
                    mesh.WallJoin(from, inside, support.Extent, OnStrip(from, false, before), baseFrom, faceFrom);
                mesh.Wall(from, to, inside, support.Extent, baseFrom, OnStrip(to, false, baseDepth),
                    faceFrom, OnStrip(to, true), anchored: true);
                previousDepth = baseDepth;
                start = next;
            }
        }

        // Match the straight segments used by the rendered face, including between cylinder strip vertices.
        Vector3 OnStrip(Vector2 uv, bool face, float baseDepth = 0)
        {
            float x = uv.X * strips;
            int i = Math.Min((int)x, strips - 1);
            return Vector3.Lerp(Point(i), Point(i + 1), x - i);

            Vector3 Point(int strip) => support.ControlPoint(strip / (float)strips, uv.Y,
                face ? depth : VrControlDepth.Flat, onShelf: shelf, reliefDepth: face ? null : baseDepth);
        }
    }

    internal void Face(Vector2 min, Vector2 max, Func<Vector2, Vector3> point, byte opacityMask)
        => Face(min, max, point(min), point(new(max.X, min.Y)), point(new(min.X, max.Y)), point(max), opacityMask);

    internal static MeshUploadData GameplayHudFace(VrMenuPanelGeometry panel)
    {
        var mesh = new VrReliefMesh();
        int strips = panel.MeshStrips;
        for (int i = 0; i < strips; i++)
        {
            float left = i / (float)strips, right = (i + 1) / (float)strips;
            mesh.Face(new(left, 0), new(right, 1), Point, byte.MaxValue);
        }
        return mesh.Build();

        Vector3 Point(Vector2 uv) => panel.ControlPoint(uv.X, uv.Y, VrControlDepth.Flat);
    }

    internal static MeshUploadData GameplayHudBacking(VrMenuPanelGeometry panel, float thickness)
    {
        var mesh = new VrReliefMesh();
        int strips = panel.MeshStrips;
        AddWall(Vector2.Zero, Vector2.UnitY, Vector2.UnitX);
        AddWall(Vector2.UnitX, Vector2.One, -Vector2.UnitX);
        for (int i = 0; i < strips; i++)
        {
            float left = i / (float)strips, right = (i + 1) / (float)strips;
            AddWall(new(left, 0), new(right, 0), Vector2.UnitY);
            AddWall(new(left, 1), new(right, 1), -Vector2.UnitY);
        }
        return mesh.Build();

        Vector3 FacePoint(Vector2 uv) => panel.ControlPoint(uv.X, uv.Y, VrControlDepth.Flat);
        Vector3 BackPoint(Vector2 uv) => panel.ControlPoint(uv.X, uv.Y, VrControlDepth.Flat,
            reliefDepth: panel.SurfaceOffset - thickness);
        void AddWall(Vector2 a, Vector2 b, Vector2 inside) =>
            mesh.Wall(a, b, inside, panel.Extent, BackPoint(a), BackPoint(b), FacePoint(a), FacePoint(b));
    }

    private void Face(Vector2 min, Vector2 max, Vector3 topLeftPoint, Vector3 topRightPoint,
        Vector3 bottomLeftPoint, Vector3 bottomRightPoint, byte opacityMask)
    {
        int first = coordinates.Count / 2;
        var topRight = new Vector2(max.X, min.Y);
        var bottomLeft = new Vector2(min.X, max.Y);
        Vertex(topLeftPoint, min, 255, opacityMask);
        Vertex(topRightPoint, topRight, 255, opacityMask);
        Vertex(bottomLeftPoint, bottomLeft, 255, opacityMask);
        Vertex(bottomRightPoint, max, 255, opacityMask);
        Quad(first);
    }

    internal void Wall(Vector2 a, Vector2 b, Vector2 inside, (int Width, int Height) extent,
        Vector3 baseA, Vector3 baseB, Vector3 faceA, Vector3 faceB, bool anchored = false, Vector4? stockArtwork = null)
    {
        int first = coordinates.Count / 2;
        Vector2 sampleA = a + EdgeInset(inside, extent), sampleB = b + EdgeInset(inside, extent);
        if (stockArtwork is { } rect)
        {
            // Stock Cairo edges include rounded and antialiased pixels; use the fill to shade the solid edge.
            Vector2 min = new(rect.X, rect.Y), max = new(rect.Z, rect.W);
            Vector2 margin = Vector2.Min(new Vector2(2) / new Vector2(extent.Width, extent.Height), (max - min) * .5f);
            sampleA = Vector2.Clamp(sampleA, min + margin, max - margin);
            sampleB = Vector2.Clamp(sampleB, min + margin, max - margin);
        }
        byte supportMask = anchored ? (byte)0 : byte.MaxValue;
        Vertex(baseA, sampleA, 192, supportMask);
        Vertex(baseB, sampleB, 192, supportMask);
        Vertex(faceA, sampleA, 192, 255);
        Vertex(faceB, sampleB, 192, 255);
        Quad(first);
    }

    private void WallJoin(Vector2 uv, Vector2 inside, (int Width, int Height) extent,
        Vector3 before, Vector3 after, Vector3 face)
    {
        int first = coordinates.Count / 2;
        uv += EdgeInset(inside, extent);
        Vertex(before, uv, 192, 0);
        Vertex(after, uv, 192, 0);
        Vertex(face, uv, 192, 255);
        indices.Add(first);
        indices.Add(first + 1);
        indices.Add(first + 2);
    }

    private static Vector2 EdgeInset(Vector2 direction, (int Width, int Height) extent) =>
        direction / new Vector2(extent.Width, extent.Height) * .5f;

    internal MeshUploadData Build() => new()
    {
        VerticesCount = coordinates.Count / 2, IndicesCount = indices.Count,
        xyz = [.. positions], Uv = [.. coordinates], Rgba = [.. colors], Indices = [.. indices]
    };

    private void Quad(int i)
    {
        indices.Add(i + 2); indices.Add(i + 3); indices.Add(i);
        indices.Add(i + 3); indices.Add(i + 1); indices.Add(i);
    }

    private void Vertex(Vector3 point, Vector2 uv, byte shade, byte mask)
    {
        positions.Add(point.X); positions.Add(point.Y); positions.Add(point.Z);
        coordinates.Add(uv.X); coordinates.Add(1 - uv.Y);
        colors.Add(shade); colors.Add(shade); colors.Add(shade); colors.Add(mask);
    }
}
