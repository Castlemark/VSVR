using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace VulkanStory.Game;

internal sealed class RoomScaleVisibility
{
    private readonly BlockPos cell = new(Dimensions.WillSetLater);
    private readonly Dictionary<(int X, int Y, int Z), Cuboidf[]?> shapes = new(64);
    internal readonly record struct Observation(bool Head, bool Torso, int Queries, int Misses, int UniqueCells, double Microseconds);
    internal Observation Last { get; private set; }
    private static readonly bool Measure = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_LOCOMOTION_HZ") != null;
    private int queries, misses;
    private readonly System.Func<BlockPos, Cuboidf[]?>? fixture;

    internal RoomScaleVisibility(System.Func<BlockPos, Cuboidf[]?>? fixture = null) => this.fixture = fixture;
    private EntityPos? body;
    private uint generation;
    private int dimension;
    private Point feet;
    private Eyes clear;
    private Point? previousBlocked;

    private readonly record struct Point(double X, double Y, double Z)
    {
        internal Point Offset(Vector3 delta) => new(X + delta.X, Y + delta.Y, Z + delta.Z);

        internal bool Teleported(Point other)
        {
            double x = X - other.X, y = Y - other.Y, z = Z - other.Z;
            const double limit = TemporalFrameState.TeleportThresholdBlocks;
            return x * x + y * y + z * z > limit * limit;
        }
    }

    private readonly record struct Eyes(Point Centre, Vector3 Separation)
    {
        internal Point Left => Centre.Offset(-Separation);
        internal Point Right => Centre.Offset(Separation);
    }

    internal void Reset()
    {
        body = null;
        Last = default;
        shapes.Clear();
    }

    internal Observation Observe(IBlockAccessor blocks, EntityPos player, uint session,
        Vec3d origin, double x, double y, double z, Vector3 halfSeparation)
    {
        // Nearby eye and torso sweeps overlap, but moving doors invalidate results next frame.
        long start = Measure ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (Measure) queries = misses = 0;
        shapes.Clear();
        var current = new Eyes(new(x, y, z), halfSeparation);
        var stance = new Point(origin.X, origin.Y, origin.Z);
        var neutral = new Eyes(new(stance.X, y, stance.Z), default);
        if (!ReferenceEquals(body, player) || session != generation || dimension != player.Dimension ||
            stance.Teleported(feet))
        {
            body = player;
            generation = session;
            dimension = player.Dimension;
            clear = neutral;
            previousBlocked = null;
        }
        feet = stance;

        // Estimate a bent torso from the hips to just below the eyes. This
        // contact is informational only, never a movement or visibility veto.
        double height = y - stance.Y;
        var hips = new Point(stance.X, stance.Y + height * .48, stance.Z);
        var chest = new Point(x, y - .25, z);
        bool torso = Intersects(blocks, hips, chest, .14);

        // A door can close on the previous sample. Don't permanently pin
        // withdrawal to a point now inside the door.
        if (Intersects(blocks, clear.Left, clear.Right)) clear = neutral;
        bool inside = Intersects(blocks, current.Left, current.Right);
        if (previousBlocked is { } previous)
        {
            // Slide the near-side reference with actual lateral/vertical
            // travel so a diagonal back to an old pose cannot mask an opening.
            if (y != previous.Y) Slide(clear.Centre with { Y = y });
            if (x != previous.X) Slide(clear.Centre with { X = x });
            if (z != previous.Z) Slide(clear.Centre with { Z = z });
        }
        bool blocked = inside || Crosses(blocks, clear, current);
        previousBlocked = blocked ? current.Centre : null;
        if (!blocked) clear = current;
        return Last = new(blocked, torso, queries, misses, shapes.Count,
            Measure ? System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds : 0);

        void Slide(Point point)
        {
            var candidate = new Eyes(point, clear.Separation);
            if (!Intersects(blocks, candidate.Left, candidate.Right) && !Crosses(blocks, clear, candidate))
                clear = candidate;
        }
    }

    private bool Crosses(IBlockAccessor blocks, Eyes from, Eyes to) =>
        Intersects(blocks, from.Left, to.Left) || Intersects(blocks, from.Right, to.Right) ||
        Intersects(blocks, from.Centre, to.Centre);

    // One millimetre closes exact seams between adjoining solid boxes.
    private bool Intersects(IBlockAccessor blocks, Point a, Point b, double radius = .001)
    {
        // Include neighbours for boxes protruding outside their owning cell.
        int maxX = (int)Math.Floor(Math.Max(a.X, b.X) + radius) + 1;
        int maxY = (int)Math.Floor(Math.Max(a.Y, b.Y) + radius) + 1;
        int maxZ = (int)Math.Floor(Math.Max(a.Z, b.Z) + radius) + 1;
        for (int y = (int)Math.Floor(Math.Min(a.Y, b.Y) - radius) - 1; y <= maxY; y++)
        for (int z = (int)Math.Floor(Math.Min(a.Z, b.Z) - radius) - 1; z <= maxZ; z++)
        for (int x = (int)Math.Floor(Math.Min(a.X, b.X) - radius) - 1; x <= maxX; x++)
        {
            if (Measure) queries++;
            if (!shapes.TryGetValue((x, y, z), out var boxes))
            {
                if (Measure) misses++;
                cell.SetAndCorrectDimension(x, y, z);
                boxes = fixture != null ? fixture(cell) :
                    blocks.GetBlock(cell, BlockLayersAccess.Solid).GetCollisionBoxes(blocks, cell);
                if (shapes.Count < 256) shapes.Add((x, y, z), boxes);
            }
            if (boxes == null) continue;
            foreach (var box in boxes)
            {
                double enter = 0, exit = 1;
                if (Clip(a.X - x, b.X - a.X, box.X1 - radius, box.X2 + radius, ref enter, ref exit) &&
                    Clip(a.Y - y, b.Y - a.Y, box.Y1 - radius, box.Y2 + radius, ref enter, ref exit) &&
                    Clip(a.Z - z, b.Z - a.Z, box.Z1 - radius, box.Z2 + radius, ref enter, ref exit))
                    return true;
            }
        }
        return false;
    }

    private static bool Clip(double origin, double delta, double min, double max, ref double enter, ref double exit)
    {
        if (delta == 0) return origin > min && origin < max;
        double first = (min - origin) / delta, last = (max - origin) / delta;
        enter = Math.Max(enter, Math.Min(first, last));
        exit = Math.Min(exit, Math.Max(first, last));
        return enter < exit;
    }
}
