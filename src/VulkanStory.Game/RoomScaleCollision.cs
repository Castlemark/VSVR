using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal static class RoomScaleCollision
{
    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityBehaviorControlledPhysics),
            nameof(EntityBehaviorControlledPhysics.ApplyTests),
            [typeof(EntityPos), typeof(EntityControls), typeof(float), typeof(bool)]),
            prefix: new HarmonyMethod(typeof(RoomScaleCollision), nameof(Before)),
            finalizer: new HarmonyMethod(typeof(RoomScaleCollision), nameof(After)));

    private readonly record struct Tick(RoomScaleMovement? Room, Vector3 Request, Vector3 Turn, Vector3 Physical,
        double X, double Z, double MotionX, double MotionZ, double WalkX, double WalkZ, bool Forward);

    // After stock acceleration/drag, before the single collision and stepping pass.
    private static void Before(EntityBehaviorControlledPhysics __instance, EntityPos __0,
        EntityControls __1, float __2, bool __3, out Tick __state)
    {
        __state = default;
        if (__3 || __instance is not EntityBehaviorPlayerPhysics || !(__2 > 0) ||
            __instance.entity.World.Side != EnumAppSide.Client ||
            !OpenXrFramePolicy.TryEyeSession(out var session) || session.OpenXrEye != 0) return;
        // Physics can run before the camera observes this frame's tracking loss.
        var input = session.Input.Input;
        var frame = input.Frame.Tracking;
        if (!frame.Focused || frame.Head.FullyTracked == null) return;
        var room = input.RoomScale;
        var physical = room.BeginTick(__0);
        var turn = room.ConsumeTurn(__0);
        var request = physical + turn;
        if (__1.IsClimbing) return;
        if (request == Vector3.Zero)
        {
            if (turn != Vector3.Zero) room.AcceptBodyTravel(default, turn, physical);
            return;
        }

        var motion = __0.Motion;
        var walk = __1.WalkVector;
        __state = new(room, request, turn, physical, __0.X, __0.Z, motion.X, motion.Z, walk.X, walk.Z, __1.Forward);
        double factor = __2 * 60f;
        motion.X += request.X / factor;
        motion.Z += request.Z / factor;
        // Smooth stepping needs TriesToMove and a horizontal probe direction.
        // Do not dispatch a synthetic key or feed it into acceleration.
        if (!__1.TriesToMove) __1.Flags[(int)EnumEntityAction.Forward] = true;
        walk.X = motion.X;
        walk.Z = motion.Z;
    }

    private static void After(EntityPos __0, EntityControls __1, float __2, Tick __state, Exception? __exception)
    {
        if (__state.Room is not { } room) return;
        __1.Flags[(int)EnumEntityAction.Forward] = __state.Forward;
        __1.WalkVector.X = __state.WalkX;
        __1.WalkVector.Z = __state.WalkZ;
        double factor = __2 * 60f;
        var motion = __0.Motion;
        // Stock clears blocked velocity. Otherwise remove just the one-tick
        // physical impulse, including when it exactly cancels stick travel.
        double x = __0.X - __state.X, z = __0.Z - __state.Z;
        float dx = __state.Request.X, dz = __state.Request.Z;
        motion.X = Restore(motion.X, __state.MotionX, dx, x);
        motion.Z = Restore(motion.Z, __state.MotionZ, dz, z);
        if (__exception == null)
            room.AcceptBodyTravel(new(Accepted(x, __state.MotionX, dx), 0, Accepted(z, __state.MotionZ, dz)),
                __state.Turn, __state.Physical);

        double Restore(double result, double original, float request, double actual)
        {
            if (__exception != null) return original;
            if (result != 0) return result - request / factor;
            return Math.Abs(actual - original * factor - request) < 1e-7 ? original : 0;
        }

        float Accepted(double actual, double original, float request) =>
            (float)Math.Clamp(actual - original * factor, Math.Min(0, request), Math.Max(0, request));
    }
}
