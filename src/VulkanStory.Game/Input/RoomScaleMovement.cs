using System.Numerics;
using Vintagestory.API.Common.Entities;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal RoomScaleMovement RoomScale { get; } = new();
}

internal sealed class RoomScaleMovement
{
    private EntityPos? body;
    private uint generation;
    private bool tracking;
    private Vector3 eyeOrigin, pivotOrigin, lastTravel;
    private Quaternion anchorToWorld;
    private float allowance;

    internal Vector3 Pivot { get; private set; }
    internal Vector3 EyeOffset { get; private set; }
    internal Vector3 PivotOffset { get; private set; }
    internal double CameraPhase { get; set; } = 1;

    internal bool Observe(EntityPos? position, XrRuntime.TrackingFrame frame, Quaternion localToAnchor,
        Vector3 translation, Quaternion localToWorld, float leanMetres)
    {
        if (!ReferenceEquals(body, position) || generation != frame.SessionGeneration)
        {
            body = position;
            generation = frame.SessionGeneration;
            tracking = false;
            EyeOffset = PivotOffset = lastTravel = default;
        }
        if (position == null || !frame.Focused || frame.Head.FullyTracked is not { } head)
        {
            tracking = false;
            return false;
        }

        // LOCAL has no floor. Use the first eye height as standing, retaining
        // subsequent physical height changes independently of stock sneak/bob.
        Vector3 eye = Vector3.Transform(head.Position, localToAnchor) + translation;
        var orientation = Quaternion.Concatenate(head.Orientation, localToAnchor);
        Pivot = eye + Vector3.Transform(new Vector3(0, -.1f, .08f), orientation);
        anchorToWorld = Quaternion.Concatenate(Quaternion.Inverse(localToAnchor), localToWorld);
        if (!tracking)
        {
            lastTravel = default;
            eyeOrigin = eye;
            pivotOrigin = Pivot;
            tracking = true;
        }
        EyeOffset = Vector3.Transform(eye - eyeOrigin, anchorToWorld);
        PivotOffset = Vector3.Transform(Pivot - pivotOrigin, anchorToWorld);
        allowance = leanMetres;
        return true;
    }

    // The camera interpolates between the last two physics positions. Cancel
    // only the physical component at that same phase, never stick travel.
    internal Vector3 ViewOffset => EyeOffset + lastTravel * (float)(1 - CameraPhase);

    internal Vector3 BeginTick(EntityPos position)
    {
        if (!tracking || !ReferenceEquals(position, body)) return default;
        lastTravel = default;
        Vector3 lean = PivotOffset;
        lean.Y = 0;
        float length = lean.Length();
        if (length <= allowance) return default;
        // Bound catch-up after obstruction to a short stock collision sweep.
        return lean * (MathF.Min(length - allowance, .1f) / length);
    }

    internal void AcceptTravel(Vector3 accepted)
    {
        lastTravel = accepted;
        var local = Vector3.Transform(accepted, Quaternion.Inverse(anchorToWorld));
        eyeOrigin += local;
        pivotOrigin += local;
        EyeOffset -= accepted;
        PivotOffset -= accepted;
    }
}
