using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal static class RoomScaleCollision
{
    private const float StockTicksPerSecond = 60f;
    private static readonly System.Reflection.MethodInfo ApplyTests = AccessTools.DeclaredMethod(typeof(EntityBehaviorControlledPhysics),
            nameof(EntityBehaviorControlledPhysics.ApplyTests),
            [typeof(EntityPos), typeof(EntityControls), typeof(float), typeof(bool)]);

    internal static void Validate()
    {
        if (ApplyTests?.GetMethodBody() == null || ApplyTests.ReturnType != typeof(void))
            throw new InvalidOperationException("Official controlled physics ApplyTests binding changed.");
        var body = PatchProcessor.GetOriginalInstructions(ApplyTests);
        if (!body.Any(i => i.operand is float scale && scale == StockTicksPerSecond) ||
            !body.Any(i => i.operand is System.Reflection.MethodInfo { Name: "ApplyTerrainCollision" }))
            throw new InvalidOperationException("Official physics timestep or terrain collision changed.");
    }

    internal static void Install(Harmony harmony) =>
        harmony.Patch(ApplyTests,
            prefix: new HarmonyMethod(typeof(RoomScaleCollision), nameof(Before)),
            finalizer: new HarmonyMethod(typeof(RoomScaleCollision), nameof(After)));

    private readonly record struct Tick(VrLocomotion? Room, VrLocomotion.Request Request,
        double Factor, double X, double Z, double MotionX, double MotionZ, double WalkX, double WalkZ, bool Forward);

    // After stock acceleration/drag, before the single collision and stepping pass.
    private static void Before(EntityBehaviorControlledPhysics __instance, EntityPos __0,
        EntityControls __1, float __2, bool __3, out Tick __state)
    {
        __state = default;
        if (__3 || __instance is not EntityBehaviorPlayerPhysics || !(__2 > 0) ||
            __instance.entity.World.Side != EnumAppSide.Client ||
            !OpenXrFramePolicy.TryEyeSession(out var session) || session.OpenXrEye != 0) return;
        // Record ladder transitions even when tracking cannot drive travel.
        var room = session.Input.Input.Locomotion;
        var travel = room.RequestTravel(__0, __1.IsClimbing);
        var request = travel.Total;
        if (request == Vector3.Zero) return;

        var motion = __0.Motion;
        var walk = __1.WalkVector;
        double factor = __2 * StockTicksPerSecond;
        __state = new(room, travel, factor, __0.X, __0.Z, motion.X, motion.Z, walk.X, walk.Z, __1.Forward);
        motion.X += request.X / factor;
        motion.Z += request.Z / factor;
        // Smooth stepping needs TriesToMove and a horizontal probe direction.
        // Do not dispatch a synthetic key or feed it into acceleration.
        if (!__1.TriesToMove) __1.Flags[(int)EnumEntityAction.Forward] = true;
        walk.X = motion.X;
        walk.Z = motion.Z;
    }

    private static void After(EntityPos __0, EntityControls __1, Tick __state, Exception? __exception)
    {
        if (__state.Room is not { } room) return;
        __1.Flags[(int)EnumEntityAction.Forward] = __state.Forward;
        __1.WalkVector.X = __state.WalkX;
        __1.WalkVector.Z = __state.WalkZ;
        double factor = __state.Factor;
        var motion = __0.Motion;
        // Stock clears blocked velocity. Otherwise remove just the one-tick
        // physical impulse, including when it exactly cancels stick travel.
        double x = __0.X - __state.X, z = __0.Z - __state.Z;
        float dx = __state.Request.Total.X, dz = __state.Request.Total.Z;
        motion.X = Restore(motion.X, __state.MotionX, dx, x);
        motion.Z = Restore(motion.Z, __state.MotionZ, dz, z);
        if (__exception == null)
            room.CompleteTravel(__state.Request, x - __state.MotionX * factor, z - __state.MotionZ * factor);

        double Restore(double result, double original, float request, double actual)
        {
            if (__exception != null) return original;
            if (result != 0) return result - request / factor;
            return Math.Abs(actual - original * factor - request) < 1e-7 ? original : 0;
        }

    }
}
