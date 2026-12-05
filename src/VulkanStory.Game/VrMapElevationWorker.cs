using System.Diagnostics;
using System.Numerics;
using Vintagestory.API.Config;
using MapView = (double X1, double Z1, double X2, double Z2);

namespace VulkanStory.Game;

internal sealed class VrMapElevationWorker
{
    internal readonly record struct Grid(MapView Bounds, double StepX, double StepZ)
    {
        internal bool TrackMissingEdges { get; init; }

        internal static Grid Around(MapView view, int samples)
        {
            const int padding = 8;
            double dx = Math.Round((view.X2 - view.X1) / (samples - 3 - 2 * padding), 8);
            double dz = Math.Round((view.Z2 - view.Z1) / (samples - 3 - 2 * padding), 8);
            double x = (Math.Floor(view.X1 / dx) - padding - .5) * dx;
            double z = (Math.Floor(view.Z1 / dz) - padding - .5) * dz;
            return new((x, z, x + samples * dx, z + samples * dz), dx, dz);
        }

        internal bool Covers(MapView view, Grid desired, double margin = .5) =>
            StepX == desired.StepX && StepZ == desired.StepZ &&
            view.X1 >= Bounds.X1 + margin * StepX && view.Z1 >= Bounds.Z1 + margin * StepZ &&
            view.X2 <= Bounds.X2 - margin * StepX && view.Z2 <= Bounds.Z2 - margin * StepZ;

        internal Vector4 TextureBounds(MapView view) =>
            VrMenuPanels.MapTextureBounds(view, Bounds);
    }

    internal readonly record struct Result(bool Filled, byte[] Pixels, double FillMs, double AgeMs);

    private readonly Dictionary<(int X, int Z), ushort[]> snapshot = new();
    private readonly Dictionary<(int X, int Z), ushort[]?> scratch = new();
    private readonly byte[] pixels;
    private readonly int samples;
    private Task<(bool Filled, double FillMs)>? job;
    private long started;

    internal VrMapElevationWorker(int samples)
    {
        this.samples = samples;
        pixels = new byte[samples * samples * 4];
    }

    internal bool Busy => job != null;

    // Called only by the render owner; the worker reads only the captured columns.
    internal double Start(Grid grid, (int X, int Y, int Z) size, int seaLevel, Func<int, int, ushort[]?> snapshotColumn)
    {
        if (Busy) throw new InvalidOperationException("The map elevation worker already has a request.");
        started = Stopwatch.GetTimestamp();
        var (x1, z1, x2, z2) = grid.Bounds;
        Span<int> xs = stackalloc int[2 * samples], zs = stackalloc int[2 * samples];
        int nx = SampleChunks(xs, x1, x2, size.X), nz = SampleChunks(zs, z1, z2, size.Z);
        for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
                if (snapshotColumn(xs[i], zs[j]) is { } heights)
                    snapshot.Add((xs[i], zs[j]), heights);
        double snapshotMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        job = Task.Run(() =>
        {
            long start = Stopwatch.GetTimestamp();
            try
            {
                bool filled = VrMenuPanels.FillMapElevation(pixels, samples, grid.Bounds, size, seaLevel,
                    (x, z) => snapshot.GetValueOrDefault((x, z)), scratch, grid.TrackMissingEdges);
                if (filled && grid.TrackMissingEdges) EncodeMissingDistance();
                return (filled, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            finally
            {
                snapshot.Clear();
                scratch.Clear();
            }
        });
        return snapshotMs;
    }

    internal bool TryTake(out Result result)
    {
        result = default;
        if (job is not { IsCompleted: true } completed) return false;
        job = null;
        var (filled, fillMs) = completed.GetAwaiter().GetResult();
        result = new(filled, pixels, fillMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return true;
    }

    private void EncodeMissingDistance()
    {
        // Chebyshev distance in texels matches the per-axis span bound of a grid triangle.
        Sweep(0, samples, 1);
        Sweep(samples - 1, -1, -1);

        void Sweep(int start, int end, int delta)
        {
            int row = 4 * samples;
            for (int y = start; y != end; y += delta)
            for (int x = start; x != end; x += delta)
            {
                int i = y * row + x * 4 + 2;
                int distance = pixels[i];
                if (distance == 0) continue;
                bool hasPreviousX = x != start;
                if (hasPreviousX) distance = Math.Min(distance, pixels[i - delta * 4] + 1);
                if (y != start)
                {
                    int previousRow = i - delta * row;
                    distance = Math.Min(distance, pixels[previousRow] + 1);
                    if (hasPreviousX) distance = Math.Min(distance, pixels[previousRow - delta * 4] + 1);
                    if (x + delta != end) distance = Math.Min(distance, pixels[previousRow + delta * 4] + 1);
                }
                pixels[i] = (byte)distance;
            }
        }
    }

    private int SampleChunks(Span<int> chunks, double min, double max, int size)
    {
        int count = 0;
        double step = (max - min) / samples;
        for (int i = 0; i < samples; i++)
        {
            double world = min + step * (i + .5);
            if (world < 0 || world >= size) continue;
            int low = (int)Math.Clamp(world - .5, 0, size - 1);
            Add(chunks, ref count, low / GlobalConstants.ChunkSize);
            Add(chunks, ref count, Math.Min(low + 1, size - 1) / GlobalConstants.ChunkSize);
        }
        return count;

        static void Add(Span<int> chunks, ref int count, int value)
        {
            if (count == 0 || chunks[count - 1] < value) chunks[count++] = value;
        }
    }
}
