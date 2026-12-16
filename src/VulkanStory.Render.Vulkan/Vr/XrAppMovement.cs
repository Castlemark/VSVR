using System.Numerics;
using Silk.NET.OpenXR;

namespace VulkanStory.Render.Vulkan.Vr;

// Shared by projection submission paths, independent of tracked views and Valve support.
internal sealed class XrAppMovement
{
    private readonly record struct Anchor(double X, double Y, double Z, Quaternion Rotation);
    private Anchor? previous, current;
    private double teleportDistance;

    internal void Record(double x, double y, double z, Quaternion rotation, double teleportThreshold)
    {
        current = double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z) &&
            MathF.Abs(rotation.LengthSquared() - 1) < .001f ? new Anchor(x, y, z, rotation) : null;
        teleportDistance = teleportThreshold;
    }

    internal Posef Delta()
    {
        var identity = new Posef { Orientation = new Quaternionf { W = 1 } };
        if (previous is not { } from || current is not { } to || from == to) return identity;
        // inverse(previous) * current. Subtract large world coordinates before narrowing.
        double x = to.X - from.X, y = to.Y - from.Y, z = to.Z - from.Z;
        if (x * x + y * y + z * z > teleportDistance * teleportDistance) return identity;
        var inverse = Quaternion.Inverse(from.Rotation);
        var offset = Vector3.Transform(new Vector3((float)x, (float)y, (float)z), inverse);
        var turn = Quaternion.Normalize(inverse * to.Rotation);
        if (turn.W < 0) turn = -turn;
        return new Posef
        {
            Position = new() { X = offset.X, Y = offset.Y, Z = offset.Z },
            Orientation = new() { X = turn.X, Y = turn.Y, Z = turn.Z, W = turn.W }
        };
    }

    internal void Finish(bool submitted)
    {
        previous = submitted ? current : null;
        Clear();
    }

    internal void Clear() => current = null;
    internal void Rebase() => previous = null;
}
