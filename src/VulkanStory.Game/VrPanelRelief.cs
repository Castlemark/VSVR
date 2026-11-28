using System.Numerics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.GameContent;
using VulkanStory.Contracts;

namespace VulkanStory.Game;

internal sealed class VrPanelRelief
{
    internal const float Distance = .026f;
    internal readonly record struct Region(Vector4 Rect, bool Raised, bool TitleBar = false)
    {
        internal float Area => (Rect.Z - Rect.X) * (Rect.W - Rect.Y);
        internal bool Contains(float u, float v) => u >= Rect.X && u <= Rect.Z && v >= Rect.Y && v <= Rect.W;
    }

    private static readonly AccessTools.FieldRef<GuiComposer, Dictionary<string, GuiElement>> StaticElements =
        AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("staticElements");
    private static readonly AccessTools.FieldRef<GuiElementInset, int> InsetDepth =
        AccessTools.FieldRefAccess<GuiElementInset, int>("depth");
    private static readonly AccessTools.FieldRef<GuiElementInset, float> InsetBrightness =
        AccessTools.FieldRefAccess<GuiElementInset, float>("brightness");
    private static readonly AccessTools.FieldRef<GuiElementDialogBackground, bool> FrameHasTitle =
        AccessTools.FieldRefAccess<GuiElementDialogBackground, bool>("withTitlebar");
    private static readonly ConditionalWeakTable<GuiElementCustomDraw, CustomShape> Shapes = new();
    [ThreadStatic] private static CustomShape? composingShape;
    private sealed class CustomShape
    {
        internal int Count;
        internal (double X, double Y, double Width, double Height) Rect;
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(GuiElementCustomDraw), nameof(GuiElementCustomDraw.ComposeElements)),
            prefix: new(typeof(VrPanelRelief), nameof(BeginShape)),
            finalizer: new(typeof(VrPanelRelief), nameof(EndShape)));
        harmony.Patch(AccessTools.Method(typeof(GuiElement), nameof(GuiElement.RoundRectangle)),
            prefix: new(typeof(VrPanelRelief), nameof(RecordRectangle)));
    }

    private static void BeginShape(GuiElementCustomDraw __instance, out CustomShape? __state)
    {
        __state = composingShape;
        composingShape = Shapes.GetOrCreateValue(__instance);
        composingShape.Count = 0;
    }

    private static void EndShape(CustomShape? __state, Exception? __exception)
    {
        if (__exception != null && composingShape != null) composingShape.Count = 0;
        composingShape = __state;
    }

    private static void RecordRectangle(double x, double y, double width, double height)
    {
        if (composingShape is not { } shape) return;
        shape.Count++;
        shape.Rect = (x, y, width, height);
    }
    private readonly Region[] regions;
    private readonly Vector4[] bodies;
    internal ReadOnlySpan<Region> Regions => regions;
    internal bool HasStockSlabs => bodies.Length != 0 || regions.Any(region => region.TitleBar);
    internal float Raise { get; }
    internal float Recess { get; }
    internal Vector4? MapRect { get; }

    internal VrPanelRelief(Region[] regions, float raise = Distance, float recess = Distance, Vector4? mapRect = null,
        Vector4[]? bodies = null)
    {
        this.regions = regions.OrderBy(region => region.Area).ThenBy(region => region.Raised).ToArray();
        this.bodies = bodies ?? [];
        (Raise, Recess, MapRect) = (raise, recess, mapRect);
    }

    internal static VrPanelRelief? Capture(VrPanelRelief? previous, IEnumerable<GuiComposer?> sections,
        (int Width, int Height) extent, float raise = Distance, float recess = Distance, bool mapHeight = false,
        bool titleThickness = false)
    {
        var found = new HashSet<Region>();
        var bodies = new HashSet<Vector4>();
        Vector4? mapRect = null;
        foreach (var section in sections)
        {
            if (section is not { Enabled: true, Composed: true }) continue;
            var elements = StaticElements(section).Values;
            var interactive = VrControlCapture.InteractiveElements(section);
            var frame = elements.OfType<GuiElementDialogBackground>()
                .Where(e => e.GetType() == typeof(GuiElementDialogBackground) && e.InsideClipBounds == null)
                .MaxBy(e => e.Bounds.OuterWidth * e.Bounds.OuterHeight);
            if (titleThickness && frame != null)
            {
                // The shade/stroke can extend beyond this solid fill. Do not extrude the blurred halo.
                double top = FrameHasTitle(frame) ? GuiElement.scaled(GuiStyle.TitleBarHeight) : 0;
                var body = VrDialogWorkspace.StaticArtworkBounds(section, frame.Bounds, extent, top, bottomInset: 1);
                if (body.HasArea) bodies.Add(VrDialogWorkspace.Normalize(body, extent));
            }
            foreach (var element in elements)
            {
                if (element.InsideClipBounds != null) continue;
                if (element is GuiElementInset inset && (InsetDepth(inset) > 0 || InsetBrightness(inset) < 1))
                {
                    // The stock map shares its bounds with a decorative inset. Keep the
                    // stock shading but seat the viewport on the panel, even with no elevation.
                    if (!interactive.Any(e => e is GuiElementMap { InsideClipBounds: null } &&
                        ReferenceEquals(e.Bounds, inset.Bounds)))
                        Add(element.Bounds, false);
                }
                else if (frame != null && !ReferenceEquals(frame, element) && element.GetType() == typeof(GuiElementDialogBackground))
                    Add(element.Bounds, true);
            }

            foreach (var element in interactive)
            {
                if ((raise > 0 || titleThickness) && element.InsideClipBounds == null &&
                    element.GetType() == typeof(GuiElementDialogTitleBar))
                {
                    var title = VrDialogWorkspace.StaticArtworkBounds(section, element.Bounds, extent);
                    if (title.HasArea) found.Add(new(VrDialogWorkspace.Normalize(title, extent), true, TitleBar: true));
                }
                else if (element.InsideClipBounds == null && element.GetType() == typeof(GuiElementHorizontalTabs))
                    Add(element.Bounds, true);
                if (mapHeight && element is GuiElementMap { InsideClipBounds: null })
                {
                    var b = element.Bounds;
                    var rect = Rect(b.renderX, b.renderY, b.InnerWidth, b.InnerHeight);
                    if (Valid(rect)) mapRect = rect;
                }
            }

            // A custom-drawn tab backing can share the entire dialog's bounds.
            // Use the authored rectangle, not those bounds or a screen identifier.
            foreach (var element in elements)
            {
                if (element is not GuiElementCustomDraw custom || custom.InsideClipBounds != null ||
                    !elements.Any(e => e is GuiElementDialogBackground && ReferenceEquals(e.Bounds, custom.Bounds)) ||
                    !Shapes.TryGetValue(custom, out var shape) || shape.Count != 1) continue;
                var (x, y, width, height) = shape.Rect;
                var b = custom.Bounds;
                x += b.renderX - b.bgDrawX;
                y += b.renderY - b.bgDrawY;
                if (width >= b.OuterWidth || height >= b.OuterHeight) continue;
                if (VrControlCapture.InteractiveElements(section).Count(e => e is GuiElementToggleButton &&
                        e.InsideClipBounds == null && e.Bounds.renderX >= x && e.Bounds.renderY >= y &&
                        e.Bounds.renderX + e.Bounds.InnerWidth <= x + width &&
                        e.Bounds.renderY + e.Bounds.InnerHeight <= y + height) >= 2)
                    AddRect(x, y, width, height, true);
            }
        }

        if (found.Count == 0 && mapRect == null && bodies.Count == 0) return null;
        if (previous != null && previous.Raise == raise && previous.Recess == recess &&
            previous.MapRect == mapRect && found.SetEquals(previous.regions) && bodies.SetEquals(previous.bodies))
            return previous;
        return new VrPanelRelief([.. found], raise, recess, mapRect, [.. bodies]);

        void Add(ElementBounds b, bool raised) => AddRect(b.renderX, b.renderY, b.OuterWidth, b.OuterHeight, raised);

        void AddRect(double x, double y, double width, double height, bool raised)
        {
            if ((raised ? raise : recess) == 0) return;
            var rect = Rect(x, y, width, height);
            if (Valid(rect)) found.Add(new(rect, raised));
        }

        Vector4 Rect(double x, double y, double width, double height) => new((float)(x / extent.Width), (float)(y / extent.Height),
            (float)((x + width) / extent.Width), (float)((y + height) / extent.Height));

        static bool Valid(Vector4 rect) => rect.X >= 0 && rect.Y >= 0 && rect.Z <= 1 && rect.W <= 1 &&
            rect.Z > rect.X && rect.W > rect.Y;
    }

    internal float DepthAt(float u, float v) => DepthOf(RegionAt(u, v));

    private float DepthOf(Region? region) => region is { } r ? r.Raised ? Raise : -Recess : 0;

    private Region? RegionAt(float u, float v)
    {
        foreach (var region in regions)
            if ((!region.Raised || Raise > 0) && region.Contains(u, v)) return region;
        return null;
    }

    internal float[] WallCuts(Vector2 a, Vector2 b)
    {
        bool vertical = a.X == b.X;
        var cuts = new List<float>();
        foreach (var region in regions)
        {
            var r = region.Rect;
            if (vertical ? a.X < r.X || a.X > r.Z : a.Y < r.Y || a.Y > r.W) continue;
            Add(vertical ? r.Y : r.X);
            Add(vertical ? r.W : r.Z);
        }
        return cuts.Count == 0 ? [] : cuts.Distinct().Order().ToArray();

        void Add(float value)
        {
            if (value > (vertical ? a.Y : a.X) && value < (vertical ? b.Y : b.X)) cuts.Add(value);
        }
    }

    internal bool ContainsRecess(Vector2 min, Vector2 max)
    {
        if (min.X >= max.X || min.Y >= max.Y) return false;
        foreach (var region in regions)
            if (!region.Raised && region.Contains(min.X, min.Y) && region.Contains(max.X, max.Y))
                return true;
        return false;
    }

    internal static readonly VrPanelRelief Empty = new([], 0, 0);
    internal const int MapSegments = 96;
    internal const int HighResolutionMapSegments = 192;

    internal bool CanShiftMapGrid(float thickness, Vector4? panelBounds, int mapSegments = MapSegments)
    {
        if (MapRect is not { } map) return false;
        if (regions.Any(region => BlocksShift(region.Rect))) return false;
        return thickness <= 0 || (!HasStockSlabs
            ? !BlocksShift(panelBounds ?? new Vector4(0, 0, 1, 1))
            : !bodies.Any(BlocksShift));

        bool BlocksShift(Vector4 rect) =>
            IsMovingCut(rect.X, map.X, map.Z) || IsMovingCut(rect.Z, map.X, map.Z) ||
            IsMovingCut(rect.Y, map.Y, map.W) || IsMovingCut(rect.W, map.Y, map.W) ||
            (rect.Y <= map.W && rect.W >= map.Y && (Inside(rect.X, map.X, map.Z) || Inside(rect.Z, map.X, map.Z))) ||
            (rect.X <= map.Z && rect.Z >= map.X && (Inside(rect.Y, map.Y, map.W) || Inside(rect.W, map.Y, map.W)));

        bool IsMovingCut(float cut, float min, float max)
        {
            float cell = (cut - min) / (max - min) * mapSegments;
            return cell > 0 && cell < mapSegments && MathF.Abs(cell - MathF.Floor(cell) - .5f) < .002f;
        }

        static bool Inside(float cut, float min, float max) => cut >= min && cut <= max;
    }

    internal static float MapGridPhase(double min, double max, int mapSegments = MapSegments)
    {
        double cell = min / ((max - min) / mapSegments);
        float phase = (float)(Math.Ceiling(cell) - cell);
        return phase == 1 ? 0 : phase;
    }

    internal MeshUploadData Mesh(VrMenuPanelGeometry panel, VrControlDepth depth, bool shelf,
        float thickness = 0, Vector4? panelBounds = null, Vector2? mapPhase = null, int mapSegments = MapSegments,
        Action<float[], float[]>? recordCuts = null)
    {
        var fallback = thickness > 0 && !HasStockSlabs ? panelBounds ?? new Vector4(0, 0, 1, 1) : (Vector4?)null;
        Vector4[] slabs = thickness > 0 ? (fallback is { } fallbackRect ? [fallbackRect] :
            bodies.Concat(regions.Where(region => region.TitleBar).Select(region => region.Rect)).ToArray()) : [];
        var fixedX = regions.SelectMany(r => new[] { r.Rect.X, r.Rect.Z }).Concat(slabs.SelectMany(r => new[] { r.X, r.Z }));
        var fixedY = regions.SelectMany(r => new[] { r.Rect.Y, r.Rect.W }).Concat(slabs.SelectMany(r => new[] { r.Y, r.W }));
        float[] xs = Enumerable.Range(0, panel.MeshStrips + 1).Select(i => i / (float)panel.MeshStrips)
            .Where(u => !mapPhase.HasValue || MapRect is not { } m || u <= m.X || u >= m.Z)
            .Concat(fixedX)
            .Concat(MapRect is { } map ? MapSteps(map.X, map.Z, mapPhase?.X, fixedX) : []).Distinct().Order().ToArray();
        float[] ys = fixedY.Append(0).Append(1)
            .Concat(MapRect is { } field ? MapSteps(field.Y, field.W, mapPhase?.Y, fixedY) : []).Distinct().Order().ToArray();
        recordCuts?.Invoke(xs, ys);
        var mesh = new VrReliefMesh();
        int width = xs.Length - 1, height = ys.Length - 1;
        var cells = new Cell[width, height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float u = (xs[x] + xs[x + 1]) * .5f, v = (ys[y] + ys[y + 1]) * .5f;
            Vector4? slab = null;
            foreach (var rect in slabs)
                if (Contains(rect, u, v)) { slab = rect; break; }
            var region = RegionAt(u, v);
            cells[x, y] = new(DepthOf(region), slab, region is { TitleBar: true } title ? title.Rect : null);
        }

        // Back-to-front for panels composed with stock painter order.
        if (Recess > 0) Faces(-Recess);
        Walls(raised: false);
        Faces(0);
        Walls(raised: true);
        if (Raise > 0)
            Faces(Raise);
        return mesh.Build();

        IEnumerable<float> MapSteps(float start, float end, float? phase, IEnumerable<float> fixedCuts)
        {
            var blocked = phase.HasValue
                ? fixedCuts.Where(c => c > start && c < end).Select(c => (int)((c - start) / (end - start) * mapSegments)).ToHashSet()
                : null;
            yield return start;
            for (int i = phase.GetValueOrDefault() == 0 ? 1 : 0; i < mapSegments; i++)
                if (blocked?.Contains(i) != true)
                    yield return start + (end - start) * ((i + phase.GetValueOrDefault()) / mapSegments);
            yield return end;
        }

        void Faces(float offset)
        {
            Vector3 Point(Vector2 uv) => panel.ControlPoint(uv.X, uv.Y, depth, shelf, offset);
            Func<Vector2, Vector3> point = Point;
            for (int y = 1; y < ys.Length; y++)
            for (int x = 1; x < xs.Length; x++)
            {
                if (cells[x - 1, y - 1].Depth != offset) continue;
                mesh.Face(new(xs[x - 1], ys[y - 1]), new(xs[x], ys[y]), point,
                    offset == 0 ? (byte)0 : byte.MaxValue);
            }

        }

        void Walls(bool raised)
        {
            for (int y = 0; y < height; y++)
            for (int x = 0; x <= width; x++)
                Wall(new(xs[x], ys[y]), new(xs[x], ys[y + 1]), Vector2.UnitX, At(x - 1, y), At(x, y));
            for (int x = 0; x < width; x++)
            for (int y = 0; y <= height; y++)
                Wall(new(xs[x], ys[y]), new(xs[x + 1], ys[y]), Vector2.UnitY, At(x, y - 1), At(x, y));

            Cell? At(int x, int y) => x >= 0 && x < width && y >= 0 && y < height ? cells[x, y] : null;

            void Wall(Vector2 a, Vector2 b, Vector2 towardAfter, Cell? before, Cell? after)
            {
                float left = before?.Depth ?? 0, right = after?.Depth ?? 0;
                var leftSlab = before?.Slab;
                var rightSlab = after?.Slab;
                bool sampleAfter;
                Vector4? artwork;
                if (leftSlab.HasValue != rightSlab.HasValue)
                {
                    sampleAfter = rightSlab.HasValue;
                    artwork = fallback.HasValue ? null : leftSlab ?? rightSlab;
                    if (sampleAfter) left = Math.Min(0, right) - thickness;
                    else right = Math.Min(0, left) - thickness;
                }
                else
                {
                    sampleAfter = left == 0 || right != 0 && right >= left;
                    artwork = sampleAfter ? after?.Title : before?.Title;
                }
                if (left == right || (Math.Max(left, right) > 0) != raised) return;
                mesh.Wall(a, b, sampleAfter ? towardAfter : -towardAfter, panel.Extent,
                    Point(a, left), Point(b, left), Point(a, right), Point(b, right), stockArtwork: artwork);
            }
        }

        Vector3 Point(Vector2 uv, float offset) => panel.ControlPoint(uv.X, uv.Y, depth, shelf, offset);
        static bool Contains(Vector4 r, float u, float v) => u >= r.X && u <= r.Z && v >= r.Y && v <= r.W;
    }

    private readonly record struct Cell(float Depth, Vector4? Slab, Vector4? Title);
}
