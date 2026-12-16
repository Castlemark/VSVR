using System.Numerics;
using Vintagestory.API.Common.Entities;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal RoomScaleMovement RoomScale { get; } = new();
}

internal sealed partial class RoomScaleMovement
{
    private EntityPos? body;
    private uint generation;
    private bool tracking;
    private bool climbing, replantAfterClimb;
    private Vector3 eyeOrigin, pivotOrigin, lastTravel;
    private Quaternion anchorToWorld;
    private float allowance;
    private readonly PhysicalWalk walk = new();

    internal Vector3 Pivot { get; private set; }
    internal Vector3 EyeOffset { get; private set; }
    internal Vector3 PivotOffset { get; private set; }
    internal double CameraPhase { get; set; } = 1;

    internal void SuspendTracking()
    {
        tracking = false;
        lastTravel = PivotOffset = default;
        ResetTurn();
    }

    internal bool Observe(EntityPos? position, XrRuntime.TrackingFrame frame, Quaternion localToAnchor,
        Vector3 translation, Quaternion localToWorld, float leanMetres)
    {
        if (!ReferenceEquals(body, position) || generation != frame.SessionGeneration)
        {
            body = position;
            generation = frame.SessionGeneration;
            climbing = replantAfterClimb = false;
            tracking = false;
            EyeOffset = PivotOffset = lastTravel = default;
        }
        if (position == null || !frame.Focused || frame.Head.FullyTracked is not { } head)
        {
            SuspendTracking();
            return false;
        }

        // LOCAL has no floor. Use the first eye height as standing, retaining
        // subsequent physical height changes independently of stock sneak/bob.
        Vector3 eye = Vector3.Transform(head.Position, localToAnchor) + translation;
        var localPivot = head.Position + Vector3.Transform(new Vector3(0, -.1f, .08f), head.Orientation);
        Pivot = Vector3.Transform(localPivot, localToAnchor) + translation;
        anchorToWorld = Quaternion.Concatenate(Quaternion.Inverse(localToAnchor), localToWorld);
        // Only raw LOCAL motion counts, never turns, anchor corrections or accepted travel.
        bool replant = !tracking || replantAfterClimb;
        allowance = walk.Observe(localPivot, frame.DisplayTime, frame.LocalSpace, replant) ? 0 : leanMetres;
        if (replant)
        {
            ResetTurn();
            lastTravel = default;
            // Recovery holds the view relative to the moving player. Dismount
            // discards horizontal ladder displacement even if both coincide.
            if (!tracking)
                eyeOrigin = eye - Vector3.Transform(EyeOffset, Quaternion.Inverse(anchorToWorld));
            if (replantAfterClimb)
            {
                eyeOrigin.X = eye.X;
                eyeOrigin.Z = eye.Z;
            }
            pivotOrigin = Pivot;
            tracking = true;
            replantAfterClimb = false;
        }
        EyeOffset = Vector3.Transform(eye - eyeOrigin, anchorToWorld);
        if (climbing) ResetTurn();
        else ObserveTurn();
        PivotOffset = Vector3.Transform(Pivot - pivotOrigin, anchorToWorld);
        return true;
    }

    // The camera interpolates between the last two physics positions. Cancel
    // room and turn travel at that same phase, never stick travel.
    internal Vector3 ViewOffset => EyeOffset + pendingTurn + lastTravel * (float)(1 - CameraPhase);

    internal Vector3 BeginTick(EntityPos position, bool isClimbing)
    {
        if (!ReferenceEquals(position, body)) return default;
        lastTravel = default;
        // Several physics ticks can precede the first pose after dismount.
        if (climbing && !isClimbing) replantAfterClimb = true;
        climbing = isClimbing;
        if (!tracking || climbing || replantAfterClimb)
        {
            ResetTurn();
            return default;
        }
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

    private sealed class PhysicalWalk
    {
        private ulong space;
        private long sampleTime;
        private Vector3 sample, start;
        private float high, low, quietSeconds;
        private bool moving, walking;

        internal bool Observe(Vector3 pivot, long time, ulong localSpace, bool reset)
        {
            float seconds = (time - sampleTime) * 1e-9f;
            if (reset || space != localSpace || seconds < 0 || seconds > .25f)
            {
                space = localSpace;
                sampleTime = time;
                sample = pivot;
                Plant(pivot);
                return false;
            }

            // Measure net travel over short intervals rather than summing tracking jitter.
            if (seconds < .08f) return walking;
            float speed = Horizontal(pivot - sample) / seconds;
            sample = pivot;
            sampleTime = time;
            if (walking)
            {
                // Give the bounded physics sweeps time to settle under the new stance.
                quietSeconds = speed < .08f ? quietSeconds + seconds : 0;
                if (quietSeconds >= .32f) Plant(pivot);
                return walking;
            }
            if (speed < .14f)
            {
                Plant(pivot);
                return false;
            }

            high = MathF.Max(high, pivot.Y);
            low = MathF.Min(low, pivot.Y);
            // A bob must reverse by a fraction of its own amplitude, above noise.
            // Longer, level strides can qualify without a detectable bob.
            float reversal = MathF.Max(.012f, (high - low) * .4f);
            bool bob = high - MathF.Max(start.Y, pivot.Y) >= reversal ||
                MathF.Min(start.Y, pivot.Y) - low >= reversal;
            float distance = Horizontal(pivot - start);
            // Require two consecutive moving intervals, even at low frame rates.
            walking = moving && distance >= (bob ? .25f : .43f)
                && MathF.Abs(pivot.Y - start.Y) <= .12f;
            moving = true;
            return walking;
        }

        private void Plant(Vector3 pivot)
        {
            start = pivot;
            high = low = pivot.Y;
            quietSeconds = 0;
            moving = walking = false;
        }

        private static float Horizontal(Vector3 delta) => new Vector2(delta.X, delta.Z).Length();
    }
}
