using System.Numerics;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal VrLocomotion Locomotion { get; } = new();
}

internal sealed partial class VrLocomotion
{
    private static class Gait
    {
        internal const float SampleSeconds = .08f, GapSeconds = .25f, SettleSeconds = .32f;
        internal const float StartMetresPerSecond = .14f, StopMetresPerSecond = .08f;
        internal const float NoiseMetres = .012f, ReversalFraction = .4f;
        internal const float StepMetres = .25f, LevelStepMetres = .43f, MaxRiseMetres = .12f;
        internal const float MaxSweepMetres = .1f;
    }

    internal readonly record struct View(Vector3 Offset, double? Height, float Border, float Blackout,
        RoomScaleVisibility? Visibility = null);
    private readonly RoomScaleVisibility visibility = new();
    internal RoomScaleVisibility.Observation Contact => visibility.Last;
    private float seconds, blackout;
    private bool canLook;
    private ulong frameId, finalizedFrame;
    private View view;
    private EntityPos? body;
    private uint generation;
    private enum TravelState { Suspended, Following, Paused, Climbing }
    private TravelState travelState;
    private Vector3 lastTravel;
    private TrackingOrigin origin;
    private float allowance;
    private readonly PhysicalWalk walk = new();

    internal double CameraPhase { get; set; } = 1;

    internal void Interrupt()
    {
        ResetFacing();
        CancelTurnAnimation();
        Transition(TravelState.Suspended);
    }

    private enum Plant { None, Feet, ResumeTracking }

    private Plant Transition(TravelState next)
    {
        if (next == travelState) return Plant.None;
        var previous = travelState;
        travelState = next;
        lastTravel = default;
        DiscardPendingBodyDisplacement();
        if (previous == TravelState.Suspended) return Plant.ResumeTracking;
        return next == TravelState.Following ? Plant.Feet : Plant.None;
    }

    internal static bool Active(ClientMain client) => client is
        { IsSingleplayer: true, EntityPlayer: { Alive: true, MountedOn: null }, MainCamera.UpdateCameraPos: true };

    internal bool BeginFrame(ClientMain? world, ClientMain? gameplay, XrRuntime xr, RendererSettings settings,
        Orientation orientation, GameInputBridge.TrackedAction<Vector2> turn, bool climbing)
    {
        frameId++;
        var frame = xr.Tracking;
        seconds = xr.FrameDeltaSeconds ?? 0;
        canLook = frame.CanLook;
        if (!canLook) blackout = 1;
        var position = world != null && Active(world) ? world.EntityPlayer.Pos : null;
        if (!ReferenceEquals(body, position) || generation != frame.SessionGeneration)
        {
            body = position;
            generation = frame.SessionGeneration;
            ResetPosture();
            Interrupt();
            visibility.Reset();
            origin = default;
            CameraPhase = 1;
        }
        float yaw = AdvanceTurn(gameplay != null ? turn : default, seconds);
        if (gameplay != null && yaw != 0)
        {
            gameplay.mouseYaw = GameMath.Mod(gameplay.mouseYaw + yaw, MathF.Tau);
            gameplay.EntityPlayer.Pos.Yaw = gameplay.mouseYaw;
        }

        var head = frame.Focused ? frame.Head.FullyTracked : null;
        var localToAnchor = xr.LocalToAnchorRotation;
        var translation = xr.LocalToAnchorTranslation;
        Vector3 eye = head is { } pose ? Vector3.Transform(pose.Position, localToAnchor) + translation : default;
        bool sneak = ObservePosture(frame.SessionGeneration, head != null ? eye.Y : null, settings, xr.FrameElapsedSeconds ?? 0);
        if (position == null || head is not { } tracked)
        {
            Transition(TravelState.Suspended);
            return sneak;
        }

        var localPivot = tracked.Position + Vector3.Transform(new Vector3(0, -.1f, .08f), tracked.Orientation);
        var pivot = Vector3.Transform(localPivot, localToAnchor) + translation;
        var next = world!.IsPaused ? TravelState.Paused :
            climbing ? TravelState.Climbing : TravelState.Following;
        // Only raw LOCAL motion counts, never turns, anchor corrections or accepted travel.
        var plant = Transition(next);
        allowance = walk.Observe(localPivot, frame.DisplayTime, frame.LocalSpace, plant != Plant.None) ? 0 : settings.VrLeanDistanceCm * .01f;
        origin.Sample(eye, pivot, orientation.AnchorToWorld(world.mouseYaw), plant);
        if (travelState == TravelState.Following) ObserveTurn(yaw);
        return sneak;
    }

    // Stock control state and interpolated feet are final now. Both eyes use this same result.
    internal View FinishFrame(ClientMain client, Vector3 eyeRadius,
        RoomScaleVisibility.ClipVolume left, RoomScaleVisibility.ClipVolume right)
    {
        if (finalizedFrame == frameId) return view;
        finalizedFrame = frameId;
        if (!Active(client) || !ReferenceEquals(body, client.EntityPlayer.Pos))
            return view = new(default, null, 0, TrackingFade());
        var player = client.EntityPlayer;
        var feet = player.CameraPos;
        var offset = ViewOffset;
        double height = ApplyPosture(player);
        visibility.Observe(client.BlockAccessor, player.Pos, generation, feet,
            feet.X + offset.X, feet.Y + height, feet.Z + offset.Z, eyeRadius, left, right);
        return view = new(offset, height, SmoothStep(borderPhase), TrackingFade(), visibility);
    }

    private float TrackingFade() =>
        blackout = !canLook ? 1 : Approach(blackout, false, RecoverySeconds);

    // The camera interpolates between the last two physics positions. Cancel
    // room and turn travel at that same phase, never stick travel.
    private Vector3 ViewOffset => origin.Eye + pendingTurn + lastTravel * (float)(1 - CameraPhase);

    private Vector3 BeginTick(bool isClimbing)
    {
        lastTravel = default;
        // A ladder can be reached between samples. Only a new pose can resume travel.
        if (isClimbing && travelState == TravelState.Following) Transition(TravelState.Climbing);
        if (travelState != TravelState.Following) return default;
        Vector3 lean = origin.Pivot;
        lean.Y = 0;
        float length = lean.Length();
        if (length <= allowance) return default;
        // Bound catch-up after obstruction to a short stock collision sweep.
        return lean * (MathF.Min(length - allowance, Gait.MaxSweepMetres) / length);
    }

    private struct TrackingOrigin
    {
        private Vector3 eyeOrigin, pivotOrigin;
        private Quaternion anchorToWorld;
        internal Vector3 Eye { get; private set; }
        internal Vector3 Pivot { get; private set; }

        internal void Sample(Vector3 eye, Vector3 pivot, Quaternion rotation, Plant plant)
        {
            anchorToWorld = rotation;
            // Preserve lean across tracking loss. Pause and climbing keep tracking the eyes.
            if (plant == Plant.ResumeTracking)
                eyeOrigin = eye - Vector3.Transform(Eye, Quaternion.Inverse(rotation));
            if (plant != Plant.None) pivotOrigin = pivot;
            eyeOrigin.Y = eye.Y;
            Eye = Vector3.Transform(eye - eyeOrigin, rotation);
            Pivot = Vector3.Transform(pivot - pivotOrigin, rotation);
        }

        internal void Accept(Vector3 step)
        {
            var local = Vector3.Transform(step, Quaternion.Inverse(anchorToWorld));
            eyeOrigin += local;
            pivotOrigin += local;
            Eye -= step;
            Pivot -= step;
        }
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
            if (reset || space != localSpace || seconds < 0 || seconds > Gait.GapSeconds)
            {
                space = localSpace;
                sampleTime = time;
                sample = pivot;
                Plant(pivot);
                return false;
            }

            // Measure net travel over short intervals rather than summing tracking jitter.
            if (seconds < Gait.SampleSeconds) return walking;
            float speed = Horizontal(pivot - sample) / seconds;
            sample = pivot;
            sampleTime = time;
            if (walking)
            {
                // Give the bounded physics sweeps time to settle under the new stance.
                quietSeconds = speed < Gait.StopMetresPerSecond ? quietSeconds + seconds : 0;
                if (quietSeconds >= Gait.SettleSeconds) Plant(pivot);
                return walking;
            }
            if (speed < Gait.StartMetresPerSecond)
            {
                Plant(pivot);
                return false;
            }

            high = MathF.Max(high, pivot.Y);
            low = MathF.Min(low, pivot.Y);
            // A bob must reverse by a fraction of its own amplitude, above noise.
            // Longer, level strides can qualify without a detectable bob.
            float reversal = MathF.Max(Gait.NoiseMetres, (high - low) * Gait.ReversalFraction);
            bool bob = high - MathF.Max(start.Y, pivot.Y) >= reversal ||
                MathF.Min(start.Y, pivot.Y) - low >= reversal;
            float distance = Horizontal(pivot - start);
            // Require two consecutive moving intervals, even at low frame rates.
            walking = moving && distance >= (bob ? Gait.StepMetres : Gait.LevelStepMetres)
                && MathF.Abs(pivot.Y - start.Y) <= Gait.MaxRiseMetres;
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
