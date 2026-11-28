using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private sealed record MapDepthFrame(int LiveMesh, float Height, double LiveFillMs, double LiveUploadMs, double SnapshotMs, double ResultAgeMs,
        float[][] LiveGeometry, float[][] LiveTerrain);
    private readonly List<MapDepthFrame> mapDepthPairs = [];
    private MapDepthFrame? pendingMapDepthFrame;
    private (int X, double Z)? mapProbeRidge;
    private static int ExpectedMapSegments => HighResolutionMapMeshHarness
        ? VrPanelRelief.HighResolutionMapSegments : VrPanelRelief.MapSegments;

    private unsafe void MeasureMapPanDepth(VrMenuPanels.Visuals visuals)
    {
        var view = DialogWorkspaceMapTrace.DrawView
            ?? throw new InvalidOperationException("No stock terrain draw for the map depth measurement.");
        var grid = DialogWorkspaceMapTrace.HeightGrid
            ?? throw new InvalidOperationException("No published elevation grid for the map depth measurement.");
        VulkanDevice.MenuSurface surface = default;
        foreach (var panel in visuals.Panels)
            if (panel.HeightField != null) { surface = panel; break; }
        var field = surface.HeightField
            ?? throw new InvalidOperationException("No displaced panel for the map depth measurement.");
        Require(field.ProbeGridSegments == ExpectedMapSegments &&
            field.ProbeTextureBounds == VrMenuPanels.MapTextureBounds(view, grid) &&
            visuals.MapReferenceMesh != surface.Mesh, "The live map did not use the registered world grid and a distinct reference mesh.");
        var ridge = mapProbeRidge ??= ((int)Math.Floor((view.X1 + view.X2) * .5), (view.Z1 + view.Z2) * .5);
        var bounds = field.Bounds;
        Span<float> probes = stackalloc float[9];
        for (int i = 0; i < probes.Length; i++)
        {
            double worldX = ridge.X + .5 + (i - 4) * .65;
            float u = (float)((worldX - view.X1) / (view.X2 - view.X1));
            Require(u is >= .125f and <= .875f, "A fixed map depth probe entered the panel edge taper.");
            probes[i] = float.Lerp(bounds.X, bounds.Z, u);
        }
        float mapV = (float)((view.Z2 - ridge.Z) / (view.Z2 - view.Z1));
        Require(mapV is >= .125f and <= .875f, "A fixed map depth probe entered the panel edge taper.");
        float v = float.Lerp(bounds.Y, bounds.W, mapV);
        const int size = VrMenuPanels.ElevationSamples;
        var pixels = new byte[size * size * 4];
        Require(VrMenuPanels.FillMapElevation(pixels, size, grid, (int.MaxValue, 319, int.MaxValue), 64, Column),
            "The map depth fixture fell outside the synthetic height field.");
        int aligned = Upload(pixels), calibration = 0;
        try
        {
            if (mapDepthPairs.Count == 0)
            {
                Array.Clear(pixels);
                for (int i = 0; i < pixels.Length; i += 4)
                    pixels[i + (i < pixels.Length / 2 ? 0 : 1)] = 64;
                calibration = Upload(pixels);
            }
            var synthetic = surface with { HeightField = field with { Texture = aligned } };
            var reference = synthetic with
            {
                Mesh = visuals.MapReferenceMesh,
                HeightField = field with { Texture = aligned, ProbeGridSegments = 0 }
            };
            var liveGeometry = new float[2][];
            var liveTerrain = new float[2][];
            for (int eye = 0; eye < 2; eye++)
            {
                if (calibration != 0)
                {
                    var flat = Device.ReadMapDepthProbe(eye, surface with { HeightField = null }, visuals.Anchor, probes, v);
                    Require(flat.All(value => MathF.Abs(value) < .00001f), "Flat map depth probe was not zero.");
                    var signed = surface with { HeightField = field with { Texture = calibration } };
                    var raised = Device.ReadMapDepthProbe(eye, signed, visuals.Anchor, probes, float.Lerp(bounds.Y, bounds.W, .33f));
                    var recessed = Device.ReadMapDepthProbe(eye, signed, visuals.Anchor, probes, float.Lerp(bounds.Y, bounds.W, .67f));
                    Require(raised.All(value => value > field.Height * .05f && value < field.Height * .26f) &&
                        recessed.All(value => value < -field.Height * .05f && value > -field.Height * .26f),
                        "Signed map depth calibration failed.");
                    var edge = Device.ReadMapDepthProbe(eye, signed, visuals.Anchor,
                        [float.Lerp(bounds.X, bounds.Z, .001f), float.Lerp(bounds.X, bounds.Z, .016f),
                            float.Lerp(bounds.X, bounds.Z, .15f)], float.Lerp(bounds.Y, bounds.W, .33f));
                    Require(edge[2] > 0 && edge[0] / edge[2] is > 0 and < .75f && MathF.Abs(edge[1] / edge[2] - 1f) < .05f,
                        $"Map relief must taper near the edge but retain full depth across the map interior. " +
                        $"Eye {eye} depths in meters: {string.Join(", ", edge)}.");
                }
                liveGeometry[eye] = Device.ReadMapDepthProbe(eye, synthetic, visuals.Anchor, probes, v);
                var expected = Device.ReadMapDepthProbe(eye, reference, visuals.Anchor, probes, v);
                Require(Agree(liveGeometry[eye], expected), "The live panel geometry differs from the CPU reference by at least 0.1 mm.");
                liveTerrain[eye] = Device.ReadMapDepthProbe(eye, surface, visuals.Anchor, probes, v);
                Require(liveTerrain[eye].Any(value => MathF.Abs(value) >= .0001f),
                    "The live game texture did not displace terrain on this pan frame.");
            }
            Require(Agree(liveTerrain[0], liveTerrain[1]), "The simulated eyes disagreed about the live terrain depth.");
            var (fill, upload, snapshot, age) = DialogWorkspaceMapTrace.TextureTiming;
            pendingMapDepthFrame = new(surface.Mesh, field.Height, fill, upload, snapshot, age, liveGeometry, liveTerrain);
        }
        finally
        {
            Device.DeleteTexture(aligned);
            if (calibration != 0) Device.DeleteTexture(calibration);
        }

        static bool Agree(float[] a, float[] b) =>
            a.Zip(b).All(pair => MathF.Abs(pair.First - pair.Second) < .0001f);

        int Upload(byte[] data)
        {
            fixed (byte* bytes = data)
                return Device.CreateTexture2D(size, size, TextureInternalFormat.Rgba8,
                    TexturePixelFormat.Rgba, (nint)bytes, generateMipmaps: false);
        }

        ushort[] Column(int x, int z)
        {
            var heights = new ushort[32 * 32];
            for (int i = 0; i < heights.Length; i++)
                heights[i] = (ushort)(64 + Math.Max(0, 220 - 90 * Math.Abs(x * 32 + i % 32 - ridge.X)));
            return heights;
        }
    }

    private object SummarizeMapPanDepth()
    {
        Require(mapDepthPairs.All(frame => frame.LiveMesh == mapDepthPairs[0].LiveMesh),
            "The live map rebuilt its mesh during the pan.");
        return new
        {
            frames = mapDepthPairs.Count,
            meshSegments = ExpectedMapSegments,
            textureSize = VrMenuPanels.ElevationSamples,
            panFramesWithoutRelief = mapPanFramesWithoutRelief,
            left = Eye(0),
            right = Eye(1),
            samples = mapDepthPairs,
        };

        object Eye(int eye)
        {
            var liveGeometry = Stats(mapDepthPairs.Select(frame => frame.LiveGeometry[eye]).ToArray());
            Require(liveGeometry.PeakDisplacementMm >= .1 && liveGeometry.RmsMm < 10 * mapDepthPairs[0].Height,
                "The world-anchored synthetic ridge was flat or moved by at least 1% of the relief scale during the pan.");
            return new
            {
                liveGeometry,
                liveTerrain = Stats(mapDepthPairs.Select(frame => frame.LiveTerrain[eye]).ToArray()),
            };
        }

        static MapDepthStats Stats(float[][] samples)
        {
            int probes = samples[0].Length;
            double squared = 0, range = 0, peak = 0;
            for (int i = 0; i < probes; i++)
            {
                double mean = samples.Average(frame => frame[i]);
                range = Math.Max(range, samples.Max(frame => frame[i]) - samples.Min(frame => frame[i]));
                foreach (var frame in samples)
                {
                    double error = frame[i] - mean;
                    squared += error * error;
                    peak = Math.Max(peak, Math.Abs(frame[i]));
                }
            }
            return new(1000 * Math.Sqrt(squared / (probes * samples.Length)), 1000 * range, 1000 * peak);
        }
    }

    private sealed record MapDepthStats(double RmsMm, double WorstPeakToPeakMm, double PeakDisplacementMm);
}
