using System.Numerics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.GameContent;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrMapElevationTests
{
    [Fact]
    public async Task ElevationWorkerMatchesSynchronousFillAcrossKnownMissingAndWorldEdges()
    {
        const int samples = VrMenuPanels.ElevationSamples;
        var view = (-12d, 15d, 712d, 185d);
        var size = (699, 256, 173);
        var grid = VrMapElevationWorker.Grid.Around(view, samples);
        var worker = new VrMapElevationWorker(samples);
        int snapshotThread = Environment.CurrentManagedThreadId;
        worker.Start(grid, size, 64, (x, z) =>
        {
            Assert.Equal(snapshotThread, Environment.CurrentManagedThreadId);
            return Column(x, z);
        });
        var expected = new byte[samples * samples * 4];
        Assert.True(VrMenuPanels.FillMapElevation(expected, samples, grid.Bounds, size, 64, Column));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        VrMapElevationWorker.Result result;
        while (!worker.TryTake(out result))
            await Task.Delay(1, timeout.Token);
        Assert.True(result.Filled);
        Assert.Equal(expected, result.Pixels);

        static ushort[]? Column(int x, int z) => (x + z) % 3 == 0 ? null :
            Enumerable.Range(0, 1024).Select(i => (ushort)(48 + (i + x * 7 + z * 31) % 188)).ToArray();
    }

    [Fact]
    public void PaddedGridReusesSmallPansButRejectsUncoveredViewsAndZoom()
    {
        const int samples = VrMenuPanels.ElevationSamples;
        var grid = VrMapElevationWorker.Grid.Around((100d, 300d, 350d, 450d), samples);
        var pan = (103d, 302d, 353d, 452d);
        Assert.True(grid.Covers(pan, VrMapElevationWorker.Grid.Around(pan, samples)));
        Assert.InRange(double.Lerp(grid.Bounds.X1, grid.Bounds.X2, grid.TextureBounds(pan).X), 102.9999, 103.0001);
        var jump = (125d, 300d, 375d, 450d);
        Assert.False(grid.Covers(jump, VrMapElevationWorker.Grid.Around(jump, samples)));
        var zoom = (110d, 310d, 340d, 440d);
        Assert.False(grid.Covers(zoom, VrMapElevationWorker.Grid.Around(zoom, samples)));
    }

    [Fact]
    public void ElevationPacketObserverInstallsAgainstTheStockClient()
    {
        var feature = VrMapHeightCapture.PacketObserver();
        var harmony = new Harmony("vulkanstory.tests.map-height-packets");
        try
        {
            feature.Validate();
            feature.Install(harmony);
            Assert.Single(harmony.GetPatchedMethods());
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    [Fact]
    public async Task CachedColumnsSurviveWorldExitAndSupplyReliefWithoutLiveChunks()
    {
        string root = Path.Combine(Path.GetTempPath(), "vulkanstory-elevation-" + Guid.NewGuid().ToString("N"));
        List<string> errors = [];
        VrMapHeightCache Open(string world) => new(root, world, (1024, 256, 1024), 64, errors.Add);
        try
        {
            var source = Open("test-world");
            ushort[] recorded = new ushort[1024];
            Array.Fill(recorded, (ushort)128);
            Assert.True(source.Capture(4, 6, recorded));
            Assert.True(source.Capture(5, 6, new ushort[1024]));
            recorded[0] = 15;
            await source.Stop().WaitAsync(TimeSpan.FromSeconds(5));

            var reopened = Open("test-world");
            try
            {
                var heights = await AwaitColumn(reopened, 4, 6);
                Assert.Equal((ushort)128, heights[0]);
                Assert.Equal((ushort)0, reopened.Lookup(5, 6)![0]);
                Assert.Null(reopened.Lookup(6, 6));
                byte[] pixels = new byte[4];
                Assert.True(VrMenuPanels.FillMapElevation(pixels, 1, (128, 192, 160, 224),
                    (1024, 256, 1024), 64, reopened.Lookup));
                // 128 is 64 blocks above sea level, one third of the 192-block positive range.
                Assert.Equal(85, pixels[0]);
                Assert.Equal(0, pixels[1]);
            }
            finally { await reopened.Stop().WaitAsync(TimeSpan.FromSeconds(5)); }

            var otherWorld = Open("different-world");
            try { Assert.Null(otherWorld.Lookup(4, 6)); }
            finally { await otherWorld.Stop().WaitAsync(TimeSpan.FromSeconds(5)); }
            Assert.Single(Directory.EnumerateFiles(root, "*.bin", SearchOption.AllDirectories));
            Assert.Empty(errors);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static async Task<ushort[]> AwaitColumn(VrMapHeightCache cache, int x, int z)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            if (cache.Lookup(x, z) is { } found) return found;
            await Task.Delay(10, timeout.Token);
        }
    }

    [Fact]
    public async Task RecaptureReplacesOneColumnWithoutDroppingItsUnloadedNeighbors()
    {
        string root = Path.Combine(Path.GetTempPath(), "vulkanstory-elevation-" + Guid.NewGuid().ToString("N"));
        VrMapHeightCache Open() => new(root, "world", (1024, 256, 1024), 64, message => throw new IOException(message));
        ushort[] Column(ushort height)
        {
            var column = new ushort[VrMapHeightCache.ColumnSize];
            Array.Fill(column, height);
            return column;
        }
        try
        {
            var source = Open();
            Assert.True(source.Capture(2, 3, Column(78)));
            Assert.True(source.Capture(3, 3, Column(82)));
            Task flushing = source.Stop();
            var revisit = Open();
            Assert.True(revisit.Capture(2, 3, Column(99)));
            await revisit.Stop().WaitAsync(TimeSpan.FromSeconds(5));
            await flushing;

            var reopened = Open();
            try
            {
                Assert.Equal((ushort)99, (await AwaitColumn(reopened, 2, 3))[0]);
                Assert.Equal((ushort)82, reopened.Lookup(3, 3)![0]);
            }
            finally { await reopened.Stop().WaitAsync(TimeSpan.FromSeconds(5)); }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task CorruptPageDoesNotPreventOtherPagesFromBeingWritten()
    {
        string root = Path.Combine(Path.GetTempPath(), "vulkanstory-elevation-" + Guid.NewGuid().ToString("N"));
        List<string> errors = [];
        VrMapHeightCache Open() => new(root, "world", (1024, 256, 1024), 64, errors.Add);
        try
        {
            var source = Open();
            ushort[] heights = new ushort[VrMapHeightCache.ColumnSize];
            Array.Fill(heights, (ushort)92);
            Assert.True(source.Capture(2, 3, heights));
            await source.Stop().WaitAsync(TimeSpan.FromSeconds(5));
            string page = Assert.Single(Directory.EnumerateFiles(root, "*.bin", SearchOption.AllDirectories));
            await File.WriteAllBytesAsync(page, [255, 255, 255, 255]);

            var update = Open();
            Assert.True(update.Capture(2, 3, heights));
            Assert.True(update.Capture(9, 3, heights));
            await update.Stop().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Single(errors);

            var reopened = Open();
            try
            {
                Assert.Equal((ushort)92, (await AwaitColumn(reopened, 2, 3))[0]);
                Assert.Equal((ushort)92, (await AwaitColumn(reopened, 9, 3))[0]);
            }
            finally { await reopened.Stop().WaitAsync(TimeSpan.FromSeconds(5)); }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task FailedWriteIsRetriedOnExitWithoutRecapture()
    {
        string root = Path.Combine(Path.GetTempPath(), "vulkanstory-elevation-" + Guid.NewGuid().ToString("N"));
        var warning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        VrMapHeightCache Open() => new(root, "world", (1024, 256, 1024), 64, _ => warning.TrySetResult());
        var cache = Open();
        try
        {
            ushort[] heights = new ushort[VrMapHeightCache.ColumnSize];
            heights[0] = 92;
            Assert.True(cache.Capture(2, 3, heights));
            await cache.Stop().WaitAsync(TimeSpan.FromSeconds(5));
            string path = Assert.Single(Directory.EnumerateFiles(root, "*.bin", SearchOption.AllDirectories));
            File.Delete(path);
            Directory.CreateDirectory(path);

            var retrying = Open();
            try
            {
                Assert.True(retrying.Capture(2, 3, heights));
                await warning.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Directory.Delete(path);
            }
            finally { await retrying.Stop().WaitAsync(TimeSpan.FromSeconds(5)); }

            var reopened = Open();
            try { Assert.Equal((ushort)92, (await AwaitColumn(reopened, 2, 3))[0]); }
            finally { await reopened.Stop().WaitAsync(TimeSpan.FromSeconds(5)); }
        }
        finally
        {
            await cache.Stop().WaitAsync(TimeSpan.FromSeconds(5));
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void HighTerrainMovesSmoothlyDuringSubBlockPanningAcrossChunkBoundaries()
    {
        TestPan(alongX: true);
        TestPan(alongX: false);

        static void TestPan(bool alongX)
        {
            var before = new ushort[32 * 32];
            var after = new ushort[32 * 32];
            Array.Fill(before, (ushort)180);
            Array.Fill(after, (ushort)220);
            byte[] image = new byte[4];
            var heights = new List<int>();
            for (int step = 0; step <= 8; step++)
            {
                double at = 31.5 + step / 8.0;
                var (x, z) = alongX ? (at, 16.0) : (16.0, at);
                Assert.True(VrMenuPanels.FillMapElevation(image, 1, (x - 1, z - 1, x + 1, z + 1),
                    (64, 319, 64), 64,
                    (cx, cz) => (alongX ? cx : cz) == 0 ? before : after));
                heights.Add(image[0]);
            }
            Assert.Equal(new[] { 116, 121, 126, 131, 136, 141, 146, 151, 156 }, heights);
        }
    }

    [Fact]
    public void ShaderShiftRejectsFixedPanelCutsThatCouldFoldTheMapGrid()
    {
        var map = new Vector4(.125f, .25f, .875f, .875f);
        var outsideTitle = new VrPanelRelief([new(new(0, 0, 1, .2f), true, TitleBar: true)], mapRect: map);
        Assert.True(outsideTitle.CanShiftMapGrid(.01f, null));
        const float fixedCut = .501f;
        var interleavedCut = new VrPanelRelief([new(new(fixedCut, 0, 1, .2f), true)], mapRect: map);
        Assert.True(interleavedCut.CanShiftMapGrid(0, null));
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900), Relief: interleavedCut);
        var uv = Assert.IsType<float[]>(interleavedCut.Mesh(panel, VrControlDepth.Flat, false, mapPhase: new Vector2(.5f)).Uv);
        var columns = uv.Where((_, i) => (i & 1) == 0).Distinct().ToArray();
        Assert.Contains(fixedCut, columns);
        Assert.DoesNotContain(.5f + .75f / (2 * VrPanelRelief.MapSegments), columns);
        var viewportOnly = new VrPanelRelief([], mapRect: map);
        Assert.False(viewportOnly.CanShiftMapGrid(.01f, map));
        Assert.True(viewportOnly.CanShiftMapGrid(0, map));
    }

    [Theory]
    [InlineData(96)]
    [InlineData(192)]
    public void WorldAnchoredMapMeshKeepsItsInteriorVerticesFixedAcrossPan(int segments)
    {
        const float top = .125f, bottom = .875f;
        const double span = 288;
        double pitch = span / segments;
        var relief = new VrPanelRelief([], mapRect: new(top, top, bottom, bottom));
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Shape: VrMenuPanelShape.Cylinder, Relief: relief);
        foreach (double start in new[] { -3.25, 0.125, 508678.0833293812 })
        {
            float phase = VrPanelRelief.MapGridPhase(start, start + span, segments);
            var uv = Assert.IsType<float[]>(relief.Mesh(panel, VrControlDepth.Flat, false, mapPhase: new Vector2(phase),
                mapSegments: segments).Uv);
            for (int axis = 0; axis < 2; axis++)
            {
                var cuts = uv.Where((_, i) => (i & 1) == axis).Select(v => axis == 0 ? v : 1 - v).Distinct().ToArray();
                Assert.Contains(top, cuts);
                Assert.Contains(bottom, cuts);
                var interior = cuts.Where(v => v > top && v < bottom).ToArray();
                Assert.Equal(segments, interior.Length);
                Assert.All(interior, v =>
                {
                    double cell = (start + (v - top) / (bottom - top) * span) / pitch;
                    Assert.InRange(Math.Abs(cell - Math.Round(cell)), 0, .0001);
                });
            }
        }
    }

    [Fact]
    public void PinFootInterpolatesTheBoundaryCellRatherThanSamplingAContinuousTaper()
    {
        int size = VrMenuPanels.ElevationSamples;
        var pixels = new byte[size * size * 4];
        for (int i = 0; i < pixels.Length; i += 4) pixels[i] = 255;
        var field = new VulkanStory.Render.Vulkan.VulkanDevice.MenuHeightField(new(0, 0, 1, 1), .4f, true, 1,
            ProbeGridShift: new(-.0032083333f, 0, 1, 1), ProbeGridSegments: 96);

        Assert.Equal(0f, VrMenuPanels.MapPinElevation(pixels, field, new(0, .5f)));
        Assert.Equal(.0704f, VrMenuPanels.MapPinElevation(pixels, field, new(.001f, .5f)), precision: 4);
        Assert.Equal(.4f, VrMenuPanels.MapPinElevation(pixels, field, new(.5f, .5f)), precision: 4);
    }

    [Fact]
    public void TurningTheMinimapDoesNotMoveAPinToADifferentTerrainHeight()
    {
        int size = VrMenuPanels.ElevationSamples;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size / 2; x++)
            pixels[(y * size + x) * 4] = 255;
        var field = new VulkanStory.Render.Vulkan.VulkanDevice.MenuHeightField(new(0, 0, 1, 1), .4f, false, 1,
            ProbeGridSegments: 96);
        var source = new Vector2(.25f, .5f);
        var halfTurn = Matrix3x2.CreateRotation(MathF.PI, new Vector2(.5f));

        Assert.Equal(.4f, VrMenuPanels.MapPinElevation(pixels, field, source, Matrix3x2.Identity), precision: 4);
        Assert.Equal(.4f, VrMenuPanels.MapPinElevation(pixels, field, source, halfTurn), precision: 4);
    }

    [Fact]
    public void VisibleMapPeakUsesTheDisplayedTerrainNotTheSliderOrThePaddedTexture()
    {
        int size = VrMenuPanels.ElevationSamples;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
            pixels[(y * size + x) * 4] = x < size / 4 ? (byte)255 : (byte)51;
        var field = new VulkanStory.Render.Vulkan.VulkanDevice.MenuHeightField(new(0, 0, 1, 1), .4f, true, 1,
            ProbeTextureBounds: new(.5f, .25f, .75f, .75f), ProbeGridSegments: 96);

        Assert.Equal(.08f, VrMenuPanels.MapVisiblePeak(pixels, field, field.Bounds, [.3f, .5f], [.3f, .7f], field.Bounds),
            precision: 4);
        Assert.Equal(.4f, VrMenuPanels.MapVisiblePeak(pixels, field with { ProbeTextureBounds = new(0, .25f, .25f, .75f) },
                field.Bounds, [.3f, .5f], [.3f, .7f], field.Bounds),
            precision: 4);
    }

    [Fact]
    public void TooltipPeakClipsPartialCellsAndIgnoresNearbySummitsOutsideItsFootprint()
    {
        int size = VrMenuPanels.ElevationSamples;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = size / 2; x < size; x++)
            pixels[(y * size + x) * 4] = 255;
        var field = new VulkanStory.Render.Vulkan.VulkanDevice.MenuHeightField(new(0, 0, 1, 1), .4f, false, 1,
            ProbeGridSegments: 96);
        float[] cuts = [0, .25f, .75f, 1];

        Assert.Equal(.12f, VrMenuPanels.MapVisiblePeak(pixels, field, field.Bounds, cuts, cuts,
            new(.30f, .35f, .40f, .55f)), precision: 4);
        Assert.Equal(0f, VrMenuPanels.MapVisiblePeak(pixels, field, field.Bounds, cuts, cuts,
            new(1, .35f, 1.1f, .55f)));
    }

    [Fact]
    public void MapReliefIgnoresInvalidHeightsButPreservesNearbyTerrain()
    {
        var column = new ushort[32 * 32];
        column[0] = 109;
        column[1] = 110;
        column[32] = 109;
        column[33] = 65534;
        column[2] = 65535;
        column[3] = 114;
        column[34] = 114;
        column[35] = 114;
        byte[] image = new byte[4];

        Assert.True(VrMenuPanels.FillMapElevation(image, 1, (.5, .5, 1.5, 1.5), (32, 319, 32), 64,
            (_, _) => column, trackMissingEdges: true));
        Assert.Equal(new byte[] { 45, 0, 255, 255 }, image);

        Assert.True(VrMenuPanels.FillMapElevation(image, 1, (2.5, .5, 3.5, 1.5), (32, 319, 32), 64,
            (_, _) => column));
        Assert.Equal(new byte[] { 50, 0, 0, 255 }, image);
    }

    [Fact]
    public void MapReliefStaysFlatWhenAllContributingHeightsAreOutOfBounds()
    {
        var column = new ushort[32 * 32];
        Array.Fill(column, (ushort)319);
        byte[] image = new byte[4];

        Assert.False(VrMenuPanels.FillMapElevation(image, 1, (.5, .5, 1.5, 1.5), (32, 319, 32), 64,
            (_, _) => column, trackMissingEdges: true));
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, image);
    }

    [Fact]
    public void HighTerrainTapersWithoutExtendingIntoAnImageryOnlyChunk()
    {
        var known = new ushort[32 * 32];
        Array.Fill(known, (ushort)220);
        byte[] image = new byte[16];
        Assert.True(VrMenuPanels.FillMapElevation(image, 2, (31.5, 15, 32.5, 17), (64, 319, 64), 64,
            (cx, _) => cx == 0 ? known : null));
        Assert.Equal(78, image[0]);
        Assert.Equal(0, image[4]);
    }

    [Fact]
    public void MapReliefUsesSeaLevelAndUnknownTerrainAsTheRestingFace()
    {
        var north = new ushort[32 * 32];
        Array.Fill(north, (ushort)64);
        north[16 * 32 + 16] = 100;
        var water = new ushort[32 * 32];
        Array.Fill(water, (ushort)64);
        var south = new ushort[32 * 32];
        Array.Fill(south, (ushort)52);
        byte[] image = new byte[4 * 4 * 4];

        Assert.True(VrMenuPanels.FillMapElevation(image, 4, (0, 0, 128, 128), (256, 256, 256), 64,
            (x, z) => (x, z) switch { (0, 0) => north, (1, 0) => water, (1, 1) => south, _ => null }));

        Assert.True(At(0, 0) > 0);
        Assert.Equal(0, At(1, 0));
        Assert.True(At(1, 1) < 0);
        Assert.Equal(0, At(0, 1));
        Assert.Equal(0, At(3, 3));
        int At(int x, int z)
        {
            int i = ((3 - z) * 4 + x) * 4;
            return image[i] - image[i + 1];
        }
    }

    [Theory]
    [InlineData(false, .026f)]
    [InlineData(true, .026f)]
    [InlineData(true, .05f)]
    public void StockMapInsetDoesNotRecessTheMeshOrItsPointerSurface(bool mapHeight, float recess)
    {
        var viewport = Bounds(120, 150, 400, 300);
        var map = (GuiElementMap)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementMap));
        map.Bounds = viewport;
        var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
        composer.Composed = composer.Enabled = true;
        AccessTools.Field(typeof(GuiComposer), "staticElements").SetValue(composer, new Dictionary<string, GuiElement>
        {
            ["mapBacking"] = Inset(viewport),
            ["otherInset"] = Inset(Bounds(600, 150, 100, 100))
        });
        AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder")
            .SetValue(composer, new List<GuiElement> { map });

        var relief = Assert.IsType<VrPanelRelief>(VrPanelRelief.Capture(null, [composer], (800, 600), recess: recess, mapHeight: mapHeight));
        Assert.Equal(mapHeight, relief.MapRect.HasValue);
        Assert.Equal(-recess, relief.DepthAt(.8f, .3f));
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (800, 600),
            Shape: VrMenuPanelShape.Flat, Relief: relief);
        var mesh = relief.Mesh(panel, VrControlDepth.Flat, false);
        var uv = Assert.IsType<float[]>(mesh.Uv);
        var xyz = Assert.IsType<float[]>(mesh.xyz);
        float baseZ = panel.SurfacePoint(.4f, .5f).Z;
        var mapVertices = Enumerable.Range(0, mesh.VerticesCount)
            .Where(i => uv[i * 2] >= .15f && uv[i * 2] <= .65f && uv[i * 2 + 1] >= .25f && uv[i * 2 + 1] <= .75f);
        if (mapHeight) Assert.NotEmpty(mapVertices);
        Assert.All(mapVertices, i => Assert.Equal(baseZ, xyz[i * 3 + 2]));

        // An oblique ray must still get the stock coordinates on the resting map surface.
        var point = panel.SurfacePoint(.4f, .5f);
        var direction = Vector3.Normalize(new Vector3(.3f, .1f, -1));
        var hit = panel.Hit(point - direction, direction)!.Value;
        Assert.InRange(Vector2.Distance(hit.Uv, new(.4f, .5f)), 0, .00001f);
        Assert.Equal(baseZ, hit.Position.Z, 5);

        static ElementBounds Bounds(int x, int y, int width, int height) => new()
        {
            ParentBounds = ElementBounds.Empty, absFixedX = x, absFixedY = y,
            absInnerWidth = width, absInnerHeight = height,
        };

        static GuiElementInset Inset(ElementBounds bounds)
        {
            var inset = (GuiElementInset)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementInset));
            inset.Bounds = bounds;
            AccessTools.Field(typeof(GuiElementInset), "depth").SetValue(inset, 2);
            return inset;
        }
    }
}
