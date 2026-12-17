using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed class RoomScaleVisibility
{
    private readonly BlockPos cell = new(Dimensions.WillSetLater);
    private readonly Dictionary<(int X, int Y, int Z), Cuboidf[]?> shapes = new(64);
    internal enum Contact { Clear, NearPlaneCandidate, Blocked, Inside, Crossed }
    internal readonly record struct Observation(Contact Left, Contact Right, bool Torso, int Queries, int Misses,
        int UniqueCells, double Microseconds);
    internal readonly record struct ClipVolume(Vector3 Min, Vector3 Max, Vector3 Centre, Vector3 Right, Vector3 Up)
    {
        internal bool Overlaps(Vector3 min, Vector3 max)
        {
            if (min.X >= Max.X || max.X <= Min.X || min.Y >= Max.Y || max.Y <= Min.Y ||
                min.Z >= Max.Z || max.Z <= Min.Z) return false;

            // Test the most inward box corner against each plane of the eye pyramid.
            return Inside(Vector3.Cross(Centre - Right, Up)) && Inside(Vector3.Cross(Up, Centre + Right)) &&
                Inside(Vector3.Cross(Right, Centre - Up)) && Inside(Vector3.Cross(Centre + Up, Right)) &&
                Inside(Vector3.Cross(Right, Up), Centre);

            bool Inside(Vector3 normal, Vector3 point = default)
            {
                var corner = new Vector3(normal.X >= 0 ? max.X : min.X, normal.Y >= 0 ? max.Y : min.Y,
                    normal.Z >= 0 ? max.Z : min.Z);
                return Vector3.Dot(normal, corner - point) > 0;
            }
        }

        internal static ClipVolume From(OpenXrEyeView eye, Quaternion toWorld, float near)
        {
            // Enclose the eye and its asymmetric near plane, including canted displays.
            var rotation = Quaternion.Normalize(Quaternion.Concatenate(eye.Orientation, toWorld));
            var centre = Vector3.Transform(-Vector3.UnitZ * near, rotation);
            var right = Vector3.Transform(Vector3.UnitX * near, rotation);
            var up = Vector3.Transform(Vector3.UnitY * near, rotation);
            var l = right * MathF.Tan(eye.AngleLeft);
            var r = right * MathF.Tan(eye.AngleRight);
            var b = up * MathF.Tan(eye.AngleDown);
            var t = up * MathF.Tan(eye.AngleUp);
            return new(Vector3.Min(Vector3.Zero, centre + Vector3.Min(l, r) + Vector3.Min(b, t)),
                Vector3.Max(Vector3.Zero, centre + Vector3.Max(l, r) + Vector3.Max(b, t)),
                centre + (l + r + b + t) * .5f, (r - l) * .5f, (t - b) * .5f);
        }
    }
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
    private readonly EyeHistory leftEye = new(), rightEye = new();
    internal EyeOcclusion Mask(int eye) => (eye == 0 ? leftEye : rightEye).Mask;

    private sealed class EyeHistory
    {
        internal readonly EyeOcclusion Mask = new();
        internal Point Clear;
        internal Point? PreviousBlocked;
    }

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
        Vec3d origin, double x, double y, double z, Vector3 halfSeparation,
        ClipVolume left = default, ClipVolume right = default)
    {
        // Nearby eye and torso sweeps overlap, but moving doors invalidate results next frame.
        long start = Measure ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (Measure) queries = misses = 0;
        shapes.Clear();
        var current = new Eyes(new(x, y, z), halfSeparation);
        var stance = new Point(origin.X, origin.Y, origin.Z);
        var neutral = new Point(stance.X, y, stance.Z);
        if (!ReferenceEquals(body, player) || session != generation || dimension != player.Dimension ||
            stance.Teleported(feet))
        {
            body = player;
            generation = session;
            dimension = player.Dimension;
            leftEye.Clear = rightEye.Clear = neutral;
            leftEye.PreviousBlocked = rightEye.PreviousBlocked = null;
        }
        feet = stance;

        // Estimate a bent torso from the hips to just below the eyes. This
        // contact is informational only, never a movement or visibility veto.
        double height = y - stance.Y;
        var hips = new Point(stance.X, stance.Y + height * .48, stance.Z);
        var chest = new Point(x, y - .25, z);
        bool torso = Sweep(blocks, hips, chest, .14);

        var leftContact = ObserveEye(leftEye, current.Left, left);
        var rightContact = ObserveEye(rightEye, current.Right, right);
        return Last = new(leftContact, rightContact, torso, queries, misses, shapes.Count,
            Measure ? System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds : 0);

        Contact ObserveEye(EyeHistory history, Point eye, ClipVolume clip)
        {
            var mask = history.Mask;
            mask.Boxes.Clear();
            var clear = history.Clear;
            // A door may have closed on the last clear position.
            if (Sweep(blocks, clear, clear)) clear = neutral;
            if (history.PreviousBlocked is { } previous)
            {
                if (eye.Y != previous.Y) Slide(clear with { Y = eye.Y });
                if (eye.X != previous.X) Slide(clear with { X = eye.X });
                if (eye.Z != previous.Z) Slide(clear with { Z = eye.Z });
            }
            mask.Blocked = Sweep(blocks, clear, eye);
            history.PreviousBlocked = mask.Blocked ? eye : null;
            history.Clear = mask.Blocked ? clear : eye;
            // A near-plane overlap isn't a crossing. Reproject it from scratch each frame.
            if (mask.Blocked)
            {
                if (!Measure) return Contact.Blocked;
                return Sweep(blocks, eye, eye) ? Contact.Inside : Contact.Crossed;
            }
            if (clip == default) return Contact.Clear;
            (mask.Centre, mask.Right, mask.Up) = (clip.Centre, clip.Right, clip.Up);
            Query(blocks, eye.Offset(clip.Min), eye.Offset(clip.Max), new NearMask(eye, clip, mask));
            return mask.Active ? Contact.NearPlaneCandidate : Contact.Clear;

            void Slide(Point point)
            {
                if (!Sweep(blocks, clear, point)) clear = point;
            }
        }
    }

    private interface IShapeConsumer
    {
        bool Visit(int x, int y, int z, Cuboidf box);
    }

    private readonly struct NearMask(Point eye, ClipVolume clip, EyeOcclusion mask) : IShapeConsumer
    {
        public bool Visit(int x, int y, int z, Cuboidf box)
        {
            // Subtract in double before rounding to eye-relative shader coordinates.
            double dx = x - eye.X, dy = y - eye.Y, dz = z - eye.Z;
            var min = new Vector3((float)(dx + box.X1), (float)(dy + box.Y1), (float)(dz + box.Z1));
            var max = new Vector3((float)(dx + box.X2), (float)(dy + box.Y2), (float)(dz + box.Z2));
            if (clip.Overlaps(min, max)) mask.Boxes.Add((min, max));
            return false;
        }
    }

    private readonly struct Segment(Point a, Point b, double radius) : IShapeConsumer
    {
        public bool Visit(int x, int y, int z, Cuboidf box)
        {
            double enter = 0, exit = 1;
            return Clip(a.X - x, b.X - a.X, box.X1 - radius, box.X2 + radius, ref enter, ref exit) &&
                Clip(a.Y - y, b.Y - a.Y, box.Y1 - radius, box.Y2 + radius, ref enter, ref exit) &&
                Clip(a.Z - z, b.Z - a.Z, box.Z1 - radius, box.Z2 + radius, ref enter, ref exit);
        }
    }

    private bool Sweep(IBlockAccessor blocks, Point a, Point b, double radius = 0) =>
        Query(blocks, new Point(Math.Min(a.X, b.X) - radius, Math.Min(a.Y, b.Y) - radius, Math.Min(a.Z, b.Z) - radius),
            new Point(Math.Max(a.X, b.X) + radius, Math.Max(a.Y, b.Y) + radius, Math.Max(a.Z, b.Z) + radius),
            new Segment(a, b, radius));

    private bool Query<T>(IBlockAccessor blocks, Point min, Point max, T consumer) where T : struct, IShapeConsumer
    {
        // Include neighbours for boxes protruding outside their owning cell.
        int maxX = (int)Math.Floor(max.X) + 1;
        int maxY = (int)Math.Floor(max.Y) + 1;
        int maxZ = (int)Math.Floor(max.Z) + 1;
        for (int y = (int)Math.Floor(min.Y) - 1; y <= maxY; y++)
        for (int z = (int)Math.Floor(min.Z) - 1; z <= maxZ; z++)
        for (int x = (int)Math.Floor(min.X) - 1; x <= maxX; x++)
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
                if (consumer.Visit(x, y, z, box)) return true;
        }
        return false;
    }

    private static bool Clip(double origin, double delta, double min, double max, ref double enter, ref double exit)
    {
        // A sweep along the shared face of two boxes must not pass through the seam.
        if (delta == 0) return origin >= min && origin <= max;
        double first = (min - origin) / delta, last = (max - origin) / delta;
        enter = Math.Max(enter, Math.Min(first, last));
        exit = Math.Min(exit, Math.Max(first, last));
        return enter < exit;
    }
}
