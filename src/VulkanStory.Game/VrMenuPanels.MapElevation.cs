using System.Diagnostics;
using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Client;
using Vintagestory.GameContent;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    internal const int ElevationSamples = 192;
    private readonly Dictionary<GuiDialog, (double X1, double Z1, double X2, double Z2)> capturedMapViews = new();
    private readonly Dictionary<GuiDialog, ElevationImage> mapElevations = new();
    private VrMapElevationWorker? elevationWorker;
    private (GuiDialog Dialog, ElevationImage Image, VrMapElevationWorker.Grid Grid, long Refresh)? pendingElevation;
    private sealed class ElevationImage
    {
        internal int Texture;
        internal long Refresh;
        internal VrMapHeightCache? Source;
        internal System.Func<int, int, ushort[]?>? Fixture;
        internal byte[]? Uploaded;
        internal (VulkanDevice.MenuHeightField Field, int Mesh, Vector4 Area, float Height)? TooltipPeak;
        internal VrMapElevationWorker.Grid? Grid;
        internal (double Fill, double Upload, double Age) Timing;
    }

    private void CaptureMapView(GuiDialog dialog)
    {
        if (MapHeight <= 0) return;
        var map = dialog.Composers.Values.Where(c => c.Enabled && c.Composed)
            .SelectMany(VrControlCapture.InteractiveElements).OfType<GuiElementMap>()
            .LastOrDefault(e => e.InsideClipBounds == null);
        if (map != null) CaptureMapView(dialog, map);
    }

    private void CaptureMapView(GuiDialog dialog, GuiElementMap map)
    {
        if (MapHeight <= 0) return;
        var view = map.CurrentBlockViewBounds;
        if (view.X2 > view.X1 && view.Z2 > view.Z1)
            capturedMapViews[dialog] = (view.X1, view.Z1, view.X2, view.Z2);
    }

    internal static Vector4 MapTextureBounds((double X1, double Z1, double X2, double Z2) view,
        (double X1, double Z1, double X2, double Z2) grid) =>
        new((float)((view.X1 - grid.X1) / (grid.X2 - grid.X1)), 1 - (float)((view.Z2 - grid.Z1) / (grid.Z2 - grid.Z1)),
            (float)((view.X2 - grid.X1) / (grid.X2 - grid.X1)), 1 - (float)((view.Z1 - grid.Z1) / (grid.Z2 - grid.Z1)));

    private readonly record struct MapElevationSample(int Texture, Vector4 Bounds, Vector2 Phase);

    private MapElevationSample? SampleMapElevation(GuiDialog dialog, IBlockAccessor blocks, int seaLevel,
        VrMapHeightCapture? capture, int segments, System.Func<int, int, ushort[]?>? fixture = null, bool trackMissingEdges = false)
    {
        if (!capturedMapViews.TryGetValue(dialog, out var view)) return null;
        var cache = capture?.Cache;
        if (!mapElevations.TryGetValue(dialog, out var image) || image.Source != cache || image.Fixture != fixture)
        {
            if (image is { Texture: not 0 }) Device.DeleteTexture(image.Texture);
            if (image != null && pendingElevation?.Image == image) pendingElevation = null;
            mapElevations[dialog] = image = new() { Source = cache, Fixture = fixture };
        }
        var size = (blocks.MapSizeX, blocks.MapSizeY, blocks.MapSizeZ);
        var worker = elevationWorker ??= new(ElevationSamples);
        var desired = VrMapElevationWorker.Grid.Around(view, ElevationSamples) with { TrackMissingEdges = trackMissingEdges };
        // A chunk must span at least one texel to guarantee it is represented in the validity mask.
        if (trackMissingEdges && Math.Max(desired.StepX, desired.StepZ) > GlobalConstants.ChunkSize) return null;
        double snapshotMs = 0;
        bool covered = image.Grid is { } grid && (!trackMissingEdges || grid.TrackMissingEdges) && grid.Covers(view, desired);
        long now = Environment.TickCount64;
        if (!worker.Busy && (image.Grid is not { } current || (trackMissingEdges && !current.TrackMissingEdges) ||
            !current.Covers(view, desired, margin: 4) || now >= image.Refresh))
        {
            if (fixture != null)
                snapshotMs = worker.Start(desired, size, seaLevel, fixture);
            else if (capture == null)
                snapshotMs = worker.Start(desired, size, seaLevel, (x, z) =>
                    blocks.GetMapChunk(x, z)?.RainHeightMap is { Length: VrMapHeightCache.ColumnSize } heights
                        ? (ushort[])heights.Clone() : null);
            if (fixture != null || capture == null || capture.TryStartElevation(worker, desired, size, seaLevel, out snapshotMs))
                pendingElevation = (dialog, image, desired, now + 250);
        }
        int texture = covered ? image.Texture : 0;
        if (DialogWorkspaceMapTrace.Active)
        {
            var (fillMs, uploadMs, ageMs) = image.Timing;
            DialogWorkspaceMapTrace.RecordHeight(view, texture, fillMs, uploadMs, snapshotMs, ageMs, image.Grid?.Bounds);
        }
        image.Timing = default;
        return texture == 0 ? null : new(texture, image.Grid!.Value.TextureBounds(view), new(
            VrPanelRelief.MapGridPhase(view.X1, view.X2, segments),
            VrPanelRelief.MapGridPhase(view.Z1, view.Z2, segments)));
    }

    private void BeginMapCaptureFrame() => capturedMapViews.Clear();

    internal bool TryPrepareMapElevation(VrMapHeightCapture? heights)
    {
        try
        {
            PublishCompletedElevation(heights?.Cache);
            return true;
        }
        catch (XrCompositionException error)
        {
            if (HasWorldPanel) EndPointer(enteringGameplay: true);
            return composer.Drop(Xr, "Map relief", null, "prepare elevation", error);
        }
    }

    private VulkanDevice.MenuHeightField MapHeightField(VrMenuPanelGeometry geometry, Vector4 textureRect,
        int elevation, Vector4 textureBounds, Vector2 phase, int segments, Vector2 uvScale)
    {
        bool curved = geometry.Shape == VrMenuPanelShape.Cylinder;
        return new(new(textureRect.X, 1 - textureRect.W, textureRect.Z, 1 - textureRect.Y),
            MapHeight, curved, elevation, textureBounds,
            new((phase.X - .5f) / segments, (.5f - phase.Y) / segments,
                (curved ? geometry.Width / geometry.CurveRadius : geometry.Width) / uvScale.X,
                geometry.Height / uvScale.Y), segments);
    }

    private void PublishCompletedElevation(VrMapHeightCache? source)
    {
        if (elevationWorker == null || !elevationWorker.TryTake(out var completed)) return;
        var request = pendingElevation;
        pendingElevation = null;
        if (request is not { } ready || ready.Image.Source != source ||
            !capturedMapViews.TryGetValue(ready.Dialog, out var view) ||
            !ready.Grid.Covers(view, VrMapElevationWorker.Grid.Around(view, ElevationSamples))) return;
        var image = ready.Image;
        image.Grid = ready.Grid;
        image.Refresh = ready.Refresh;
        bool trace = DialogWorkspaceMapTrace.Active;
        double uploadMs = PublishElevation(image, completed.Filled, completed.Pixels, trace);
        if (trace) image.Timing = (completed.FillMs, uploadMs, completed.AgeMs);
    }

    private unsafe double PublishElevation(ElevationImage image, bool filled, byte[] data, bool trace)
    {
        if (!filled)
        {
            if (image.Texture != 0) Device.DeleteTexture(image.Texture);
            image.Texture = 0;
            return 0;
        }
        if (image.Texture != 0 && data.AsSpan().SequenceEqual(image.Uploaded)) return 0;
        long start = trace ? Stopwatch.GetTimestamp() : 0;
        fixed (byte* pixels = data)
        {
            if (image.Texture == 0)
                image.Texture = Device.CreateTexture2D(ElevationSamples, ElevationSamples, TextureInternalFormat.Rgba8,
                    TexturePixelFormat.Rgba, (nint)pixels, generateMipmaps: false);
            else
                Device.UploadTexture2D(image.Texture, 0, 0, 0, ElevationSamples, ElevationSamples,
                    TexturePixelFormat.Rgba, (nint)pixels);
        }
        double uploadMs = trace ? Stopwatch.GetElapsedTime(start).TotalMilliseconds : 0;
        image.Uploaded ??= new byte[data.Length];
        data.CopyTo(image.Uploaded, 0);
        image.TooltipPeak = null;
        return uploadMs;
    }

    internal static bool FillMapElevation(Span<byte> pixels, int samples, (double X1, double Z1, double X2, double Z2) view,
        (int X, int Y, int Z) size, int seaLevel, System.Func<int, int, ushort[]?> columnHeight,
        Dictionary<(int X, int Z), ushort[]?>? columns = null, bool trackMissingEdges = false)
    {
        // Sea level is the panel face. A fixed world-relative scale avoids relief breathing as the map pans or zooms.
        int floor = Math.Max(0, seaLevel - 16);
        float scale = 255f / Math.Max(1, size.Y - seaLevel);
        columns ??= new();
        columns.Clear();
        const int chunkSize = GlobalConstants.ChunkSize;
        bool known = false;
        double stepX = (view.X2 - view.X1) / samples, stepZ = (view.Z2 - view.Z1) / samples;
        (int X0, int X1, int Z0, int Z1) previous = (-1, -1, -1, -1);
        ushort[]? topLeft = null, topRight = null, bottomLeft = null, bottomRight = null;
        for (int j = 0; j < samples; j++)
        {
            double worldZ = view.Z1 + stepZ * (j + .5);
            double sampleZ = Math.Max(0, Math.Min(size.Z - 1, worldZ - .5));
            int z0 = (int)sampleZ, z1 = Math.Min(z0 + 1, size.Z - 1);
            float tz = (float)(sampleZ - z0);
            int row0 = (z0 % chunkSize) * chunkSize, row1 = (z1 % chunkSize) * chunkSize;
            for (int i = 0; i < samples; i++)
            {
                double worldX = view.X1 + stepX * (i + .5);
                int encoded = 0;
                bool valid = false;
                if (worldX >= 0 && worldX < size.X && worldZ >= 0 && worldZ < size.Z)
                {
                    // Block heights live at cell centers, including on either side of a chunk boundary.
                    double sampleX = Math.Clamp(worldX - .5, 0, size.X - 1);
                    int x0 = (int)sampleX, x1 = Math.Min(x0 + 1, size.X - 1);
                    float tx = (float)(sampleX - x0);
                    var key = (X0: x0 / chunkSize, X1: x1 / chunkSize, Z0: z0 / chunkSize, Z1: z1 / chunkSize);
                    if (key != previous)
                    {
                        topLeft = Column(key.X0, key.Z0);
                        topRight = key.X1 == key.X0 ? topLeft : Column(key.X1, key.Z0);
                        bottomLeft = key.Z1 == key.Z0 ? topLeft : Column(key.X0, key.Z1);
                        bottomRight = key.Z1 == key.Z0 ? topRight : key.X1 == key.X0 ? bottomLeft : Column(key.X1, key.Z1);
                        previous = key;
                    }
                    int left = x0 % chunkSize, right = x1 % chunkSize;
                    bool east = tx >= .5f, south = tz >= .5f;
                    if ((south ? (east ? bottomRight : bottomLeft) : (east ? topRight : topLeft)) != null)
                    {
                        int? a = Offset(topLeft, row0 + left), b = Offset(topRight, row0 + right);
                        int? c = Offset(bottomLeft, row1 + left), d = Offset(bottomRight, row1 + right);
                        if (a.HasValue || b.HasValue || c.HasValue || d.HasValue)
                        {
                            float value;
                            if (a is int heightA && b is int heightB && c is int heightC && d is int heightD)
                                value = Bilinear(heightA, heightB, heightC, heightD, tx, tz);
                            else if (topLeft != null && topRight != null && bottomLeft != null && bottomRight != null)
                            {
                                // Renormalize the bilinear weights over valid heights. Exactly on an
                                // invalid cell center, borrow the mean of the available neighbors.
                                float weight = Bilinear(a.HasValue ? 1 : 0, b.HasValue ? 1 : 0,
                                    c.HasValue ? 1 : 0, d.HasValue ? 1 : 0, tx, tz);
                                value = weight > 0
                                    ? Bilinear(a ?? 0, b ?? 0, c ?? 0, d ?? 0, tx, tz) / weight
                                    : Mean(a, b, c, d);
                            }
                            else
                            {
                                // Patch invalid samples in present chunks without lifting an edge shared with a missing chunk.
                                float fallback = Mean(a, b, c, d);
                                float hA = topLeft != null ? a ?? fallback : 0, hB = topRight != null ? b ?? fallback : 0;
                                float hC = bottomLeft != null ? c ?? fallback : 0, hD = bottomRight != null ? d ?? fallback : 0;
                                float north = topLeft != null && topRight != null ? (hA + hB) * .5f : 0;
                                float west = topLeft != null && bottomLeft != null ? (hA + hC) * .5f : 0;
                                float eastEdge = topRight != null && bottomRight != null ? (hB + hD) * .5f : 0;
                                float southEdge = bottomLeft != null && bottomRight != null ? (hC + hD) * .5f : 0;
                                float u = tx * 2 - (east ? 1 : 0), v = tz * 2 - (south ? 1 : 0);
                                value = (east, south) switch
                                {
                                    (false, false) => Bilinear(hA, north, west, 0, u, v),
                                    (true, false) => Bilinear(north, hB, 0, eastEdge, u, v),
                                    (false, true) => Bilinear(west, 0, hC, southEdge, u, v),
                                    _ => Bilinear(0, eastEdge, southEdge, hD, u, v)
                                };
                            }
                            encoded = (int)Math.Clamp(MathF.Round(value * scale), -255, 255);
                            known = valid = true;
                        }
                    }
                }
                // Invert V; separate positive and negative channels retain an exact zero at sea level.
                int index = ((samples - 1 - j) * samples + i) * 4;
                pixels[index] = (byte)Math.Max(0, encoded);
                pixels[index + 1] = (byte)Math.Max(0, -encoded);
                pixels[index + 2] = trackMissingEdges && valid ? byte.MaxValue : (byte)0;
                pixels[index + 3] = 255;
            }
        }
        columns.Clear();
        return known;

        ushort[]? Column(int x, int z)
        {
            if (columns.TryGetValue((x, z), out var heights)) return heights;
            heights = columnHeight(x, z);
            return columns[(x, z)] = heights is { Length: chunkSize * chunkSize } ? heights : null;
        }

        int? Offset(ushort[]? heights, int index) => heights != null && heights[index] < size.Y
            ? Math.Max(floor, heights[index]) - seaLevel : null;

        static float Mean(int? a, int? b, int? c, int? d) =>
            (float)((a ?? 0) + (b ?? 0) + (c ?? 0) + (d ?? 0)) /
            ((a.HasValue ? 1 : 0) + (b.HasValue ? 1 : 0) + (c.HasValue ? 1 : 0) + (d.HasValue ? 1 : 0));

        static float Bilinear(float a, float b, float c, float d, float u, float v) =>
            float.Lerp(float.Lerp(a, b, u), float.Lerp(c, d, u), v);
    }

    private void PruneMapElevation()
    {
        if (mapElevations.Count == 0) return;
        foreach (var (dialog, image) in mapElevations)
            if (!capturedMapViews.ContainsKey(dialog))
            {
                if (image.Texture != 0) Device.DeleteTexture(image.Texture);
                if (pendingElevation?.Image == image) pendingElevation = null;
                mapElevations.Remove(dialog);
            }
    }

    private void ReleaseMapElevation()
    {
        capturedMapViews.Clear();
        PruneMapElevation();
    }

}
