using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace VulkanStory.Game;

// Repeat only ScreenManager.Render, after OnNewFrame has drained tasks once.
// The second world pass skips MainRenderLoop's simulation preamble and the
// MainGameLoop task drain; render callbacks still run with a zero time step.
internal static class OpenXrConsumerPatches
{
    private const string Owner = "vulkanstory.routing.openxr";
    private static readonly MethodInfo Render = AccessTools.Method(typeof(ScreenManager), "Render", [typeof(float)]);
    private static readonly MethodInfo WorldRender = AccessTools.Method(typeof(ClientMain), nameof(ClientMain.MainRenderLoop), [typeof(float)]);
    private static readonly MethodInfo Stage = AccessTools.Method(typeof(ClientMain), nameof(ClientMain.TriggerRenderStage), [typeof(EnumRenderStage), typeof(float)]);
    private static readonly MethodInfo EntityBefore = AccessTools.Method(typeof(SystemRenderEntities), "OnBeforeRender", [typeof(float)]);
    private static readonly MethodInfo PlayerBefore = AccessTools.DeclaredMethod(typeof(EntityPlayerShapeRenderer),
        nameof(EntityPlayerShapeRenderer.BeforeRender), [typeof(float)]);
    private static readonly MethodInfo HeadFrame = AccessTools.DeclaredMethod(typeof(PlayerHeadController),
        nameof(PlayerHeadController.OnFrame), [typeof(float)]);
    private static readonly MethodInfo ApplyFlying = AccessTools.DeclaredMethod(typeof(PModulePlayerInAir),
        nameof(PModulePlayerInAir.ApplyFlying), [typeof(float), typeof(Entity), typeof(EntityPos), typeof(EntityControls)]);
    private static readonly MethodInfo AnimateEntity = AccessTools.Method(typeof(IAnimationManager), nameof(IAnimationManager.OnClientFrame), [typeof(float)]);
    private static readonly MethodInfo PoolFrame = AccessTools.Method(typeof(MeshDataPoolMasterManager), nameof(MeshDataPoolMasterManager.OnFrame),
        [typeof(float), typeof(float[]), typeof(float[])]);
    private static readonly Type CloudMap = typeof(Vintagestory.GameContent.EntityShapeRenderer).Assembly.GetType("FluffyClouds.CloudRendererMap", true)!;
    // These callbacks publish or mutate shared world state, never view resources.
    private static readonly MethodInfo[] LogicalFrameUpdates =
    [
        AccessTools.Method(typeof(AmbientManager), nameof(AmbientManager.UpdateAmbient), [typeof(float)]),
        AccessTools.Method(typeof(ChunkTesselatorManager), nameof(ChunkTesselatorManager.OnBeforeFrame), [typeof(float)]),
        AccessTools.Method(typeof(SystemRenderTerrain), "UpdatePerformanceInfo", [typeof(float)]),
        AccessTools.Method(typeof(GuiManager), nameof(GuiManager.OnBeforeRenderFrame3D), [typeof(float)]),
        AccessTools.Method(typeof(GuiManager), nameof(GuiManager.OnFinalizeFrame), [typeof(float)]),
        AccessTools.Method(typeof(SystemCinematicCamera), nameof(SystemCinematicCamera.OnFinalizeFrame), [typeof(float)]),
        AccessTools.Method(typeof(ClientMain).Assembly.GetType("Vintagestory.Client.NoObf.SystemCompressChunks", true)!,
            "OnFinalizeFrame", [typeof(float)]),
        AccessTools.Method(typeof(SystemMouseInWorldInteractions), nameof(SystemMouseInWorldInteractions.OnFinalizeFrame), [typeof(float)]),
        AccessTools.Method(typeof(SystemScreenshot), nameof(SystemScreenshot.OnFrameDone), [typeof(float)]),
        AccessTools.Method(typeof(SystemScreenshot), "AfterFinalCompo", [typeof(float)]),
        AccessTools.Method(typeof(SystemVideoRecorder), nameof(SystemVideoRecorder.OnFinalizeFrame), [typeof(float)]),
        AccessTools.Method(typeof(SystemSoundEngine), nameof(SystemSoundEngine.OnRenderFrame), [typeof(float), typeof(EnumRenderStage)]),
        AccessTools.Method(typeof(AnimationUtil), nameof(AnimationUtil.OnRenderFrame), [typeof(float), typeof(EnumRenderStage)]),
        AccessTools.Method(typeof(PerceptionEffects), nameof(PerceptionEffects.OnBeforeGameRender), [typeof(float)]),
        AccessTools.Method(CloudMap, "CloudTick", [typeof(float)]),
    ];
    // The draws still run twice; only their shared dither/frame counters step once.
    private static readonly (MethodInfo Method, string Field, int Count)[] ViewFrameCounters =
    [
        (AccessTools.Method(typeof(ClientMain).Assembly.GetType("Vintagestory.Client.NoObf.SystemRenderSkyColor", true)!,
            "OnRenderFrame3D", [typeof(float)]), "frameSeed", 2),
        (AccessTools.Method(typeof(ClientMain).Assembly.GetType("Vintagestory.Client.NoObf.SystemRenderNightSky", true)!,
            "OnRenderFrame3D", [typeof(float)]), "frameSeed", 1),
        (AccessTools.Method(typeof(Vintagestory.GameContent.EntityShapeRenderer).Assembly.GetType("FluffyClouds.CloudRendererVolumetric", true)!,
            "OnRenderFrame", [typeof(float), typeof(EnumRenderStage)]), "frame", 1),
    ];
    private static readonly Action<ScreenManager, float> OriginalRender = AccessTools.MethodDelegate<Action<ScreenManager, float>>(Render);
    private static readonly AccessTools.FieldRef<PlayerCamera, ClientMain> CameraClient = AccessTools.FieldRefAccess<PlayerCamera, ClientMain>("game");
    private static readonly AccessTools.FieldRef<PlayerCamera, Vec3d> PreviousPosition = AccessTools.FieldRefAccess<PlayerCamera, Vec3d>("prevPos");
    internal static readonly AccessTools.FieldRef<ClientMain, double[]> Perspective = AccessTools.FieldRefAccess<ClientMain, double[]>("set3DProjectionTempMat4");

    internal static StartupPatchGroup CreateGroup(ProcessRuntime owner)
    {
        return OwnedHarmonyGroup.Create("openxr", Owner, () =>
        {
            if (Render?.ReturnType != typeof(void) || CameraClient == null || Perspective == null)
                throw new InvalidOperationException("Official stereo render/camera bindings changed.");
            FindBeforeStage(PatchProcessor.GetOriginalInstructions(WorldRender));
            CheckShadowStages(PatchProcessor.GetOriginalInstructions(WorldRender));
            CheckEntityBefore(PatchProcessor.GetOriginalInstructions(EntityBefore));
            if (HeadFrame?.ReturnType != typeof(void) ||
                AccessTools.Field(typeof(PlayerHeadController), "entityPlayer")?.FieldType != typeof(EntityPlayer) ||
                PlayerBefore?.ReturnType != typeof(void) ||
                AccessTools.Field(typeof(EntityShapeRenderer), "player")?.FieldType != typeof(IClientPlayer))
                throw new InvalidOperationException("Official player render-mode bindings changed.");
            GameplayCrosshairHook.Validate();
            GameplayAimPromptHook.Validate();
            RoomScaleCollision.Validate();
            if (ApplyFlying?.ReturnType != typeof(void) || ApplyFlying.GetMethodBody() == null)
                throw new InvalidOperationException("Official player flight physics changed.");
            foreach (var method in LogicalFrameUpdates.Append(PoolFrame))
                if (method?.ReturnType != typeof(void) || method.GetMethodBody() == null)
                    throw new InvalidOperationException("Official logical-frame callback changed.");
            foreach (var counter in ViewFrameCounters)
                CheckFrameCounter(PatchProcessor.GetOriginalInstructions(counter.Method), counter.Field, counter.Count);
        }, () => OpenXrFramePolicy.Bind(owner), harmony =>
        {
            harmony.Patch(Render, prefix: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(StereoRender)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(ClientMain), nameof(ClientMain.MainGameLoop), [typeof(float)]),
                prefix: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(GameLoop)) { priority = Priority.First });
            harmony.Patch(WorldRender, transpiler: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(WorldTranspiler)) { priority = Priority.First });
            harmony.Patch(EntityBefore, transpiler: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(EntityBeforeTranspiler)) { priority = Priority.First });
            harmony.Patch(PlayerBefore, prefix: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(BindLocalPlayer)));
            harmony.Patch(HeadFrame, postfix: new HarmonyMethod(typeof(OpenXrFramePolicy), nameof(OpenXrFramePolicy.ApplyPlayerFacing)));
            GameplayCrosshairHook.Install(harmony);
            GameplayAimPromptHook.Install(harmony);
            RoomScaleCollision.Install(harmony);
            harmony.Patch(ApplyFlying,
                prefix: new HarmonyMethod(typeof(OpenXrFramePolicy), nameof(OpenXrFramePolicy.BeginGlide)) { priority = Priority.Last },
                finalizer: new HarmonyMethod(typeof(OpenXrFramePolicy), nameof(OpenXrFramePolicy.EndGlide)) { priority = Priority.First });
            harmony.Patch(PoolFrame, prefix: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(PoolView)) { priority = Priority.First });
            foreach (var method in LogicalFrameUpdates)
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(LogicalFrameUpdate)) { priority = Priority.First });
            foreach (var counter in ViewFrameCounters)
                harmony.Patch(counter.Method, transpiler: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(FrameCounterTranspiler)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(PlayerCamera), nameof(PlayerCamera.OnBeforeRenderFrame3D)),
                prefix: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(CameraUpdate)) { priority = Priority.First },
                transpiler: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(CameraInterpolation)),
                postfix: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(CameraUpdated)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(ClientMain), nameof(ClientMain.Set3DProjection), [typeof(float), typeof(float)]),
                prefix: new HarmonyMethod(typeof(OpenXrConsumerPatches), nameof(Projection)) { priority = Priority.First });
        }, () => OpenXrFramePolicy.Unbind(owner));
    }

    // Stock selects the camera mode before its base callback binds the player, and
    // that callback waits for a mesh. Don't render the full body around the startup camera.
    private static void BindLocalPlayer(EntityPlayerShapeRenderer __instance, ref IClientPlayer? ___player)
    {
        if (___player == null && OpenXrFramePolicy.TryEyeSession(out var session) &&
            session.WorldGuiClient?.Player is { } local && ReferenceEquals(__instance.entity, local.Entity))
            ___player = local;
    }

    private static bool LogicalFrameUpdate() => OpenXrFramePolicy.AdvanceLogicalFrame();
    private static bool IsFrameCounterStep(IReadOnlyList<CodeInstruction> body, int index, string field) =>
        index > 0 && index + 1 < body.Count && body[index].LoadsConstant(1) && body[index + 1].opcode == OpCodes.Add &&
        body[index - 1].opcode == OpCodes.Ldfld && body[index - 1].operand is FieldInfo { FieldType: var type, Name: var name } &&
        type == typeof(int) && name == field;
    private static void CheckFrameCounter(IReadOnlyList<CodeInstruction> body, string field, int expected)
    {
        if (Enumerable.Range(0, body.Count).Count(index => IsFrameCounterStep(body, index, field)) != expected)
            throw new InvalidOperationException("Official view frame-counter anchors changed: " + field);
    }
    private static IEnumerable<CodeInstruction> FrameCounterTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var body = instructions.ToList();
        var counter = ViewFrameCounters.Single(value => value.Method.Equals(__originalMethod));
        CheckFrameCounter(body, counter.Field, counter.Count);
        for (int index = 0; index < body.Count; index++)
        {
            var instruction = body[index];
            if (IsFrameCounterStep(body, index, counter.Field))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(OpenXrFramePolicy), nameof(OpenXrFramePolicy.FrameCounterStep));
            }
            yield return instruction;
        }
    }
    private static bool PoolView(MeshDataPoolMasterManager __instance, float __0, float[] __1, float[] __2) =>
        OpenXrFramePolicy.UpdatePoolView(__instance, __0, __1, __2);
    private static void CheckEntityBefore(IReadOnlyList<CodeInstruction> body)
    {
        if (body.Count(instruction => instruction.Calls(AnimateEntity)) != 1)
            throw new InvalidOperationException("Official entity animation frame anchor changed.");
    }
    private static IEnumerable<CodeInstruction> EntityBeforeTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList(); CheckEntityBefore(body);
        foreach (var instruction in body)
        {
            if (instruction.Calls(AnimateEntity))
            {
                // Visibility and renderer preparation remain view-dependent.
                // Animation callbacks, triggers and sounds advance on the left.
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(OpenXrFramePolicy), nameof(OpenXrFramePolicy.Animate));
            }
            yield return instruction;
        }
    }
    private static bool StereoRender(ScreenManager __instance, float __0) =>
        OpenXrFramePolicy.RenderStockScreen(__instance, __0, OriginalRender);
    private static bool GameLoop(ClientMain __instance) => OpenXrFramePolicy.RunStockGameLoop(__instance);
    private static bool CameraUpdate() => OpenXrFramePolicy.AdvanceLogicalFrame();

    private static IEnumerable<CodeInstruction> CameraInterpolation(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        var remainder = AccessTools.Field(typeof(PlayerCamera), "physicsUnsimulatedSeconds");
        // Change only the sample used for interpolation, not the subsequent accumulator update.
        int sample = -1;
        for (int i = 0; i + 3 < body.Count; i++)
        {
            if (!body[i].LoadsField(remainder) || !body[i + 1].IsLdloc() ||
                body[i + 2].opcode != OpCodes.Conv_R8 || body[i + 3].opcode != OpCodes.Div) continue;
            if (sample >= 0) throw new InvalidOperationException("Ambiguous camera interpolation sample.");
            sample = i + 4;
        }
        if (sample < 0) throw new InvalidOperationException("Official camera interpolation changed.");
        body.InsertRange(sample, [
            new CodeInstruction(OpCodes.Ldarg_0),
            CodeInstruction.Call(typeof(OpenXrConsumerPatches), nameof(DisplayPhase))
        ]);
        return body;
    }

    private static double DisplayPhase(double phase, PlayerCamera camera)
    {
        if (!OpenXrFramePolicy.TryEyeSession(out var session) || session.OpenXrEye != 0) return phase;
        double result = PredictPhase(phase, camera, session);
        session.Input.Input.Locomotion.CameraPhase = result;
        return result;
    }

    private static double PredictPhase(double phase, PlayerCamera camera, GameRenderSession session)
    {
        if (session.VrMotionDelta is not float delta || !(delta > 0) || !camera.UpdateCameraPos ||
            phase is not (>= 0 and < 1)) return phase;

        var player = CameraClient(camera).EntityPlayer;
        var position = player.Pos;
        var previous = PreviousPosition(camera);
        double x = position.X - previous.X, y = position.Y - previous.Y, z = position.Z - previous.Z;
        if (x * x + y * y + z * z > TemporalFrameState.TeleportThresholdBlocks * TemporalFrameState.TeleportThresholdBlocks)
            return phase;

        // Camera (order 0) precedes player physics (order 1). Advance the last
        // remainder by one XR interval; phase 2 is one tick beyond the latest pose.
        double target = phase + delta / (double)(1f / 60f);
        if (target <= 1) return target;
        if (player.CollidedHorizontally || player.MountedOn != null) return 1;

        // WalkVector still reflects the previous tick. Compare current intent
        // with the last displacement before extending it past the known position.
        var controls = player.Controls;
        int forward = (controls.Forward ? 1 : 0) - (controls.Backward ? 1 : 0);
        int left = (controls.Left ? 1 : 0) - (controls.Right ? 1 : 0);
        var (sin, cos) = Math.SinCos(position.Yaw);
        double along = x * (forward * sin + left * cos) + z * (forward * cos - left * sin);
        if (along <= 0 || x * position.Motion.X + z * position.Motion.Z <= 0) return 1;
        return Math.Min(2, target);
    }

    private static void CameraUpdated(PlayerCamera __instance)
    {
        if (OpenXrFramePolicy.TryEyeSession(out var session)) session.ApplyEyeCamera(CameraClient(__instance));
    }
    private static bool Projection(ClientMain __instance, float __0)
    {
        if (!OpenXrFramePolicy.TryEyeSession(out var session)) return true;
        double[] matrix = Perspective(__instance);
        session.FillEyeProjection(matrix, __instance.MainCamera.ZNear, __0);
        __instance.GlMatrixModeProjection();
        __instance.GlLoadMatrix(matrix);
        __instance.shUniforms.ZNear = __instance.MainCamera.ZNear;
        __instance.shUniforms.ZFar = __0;
        __instance.GlMatrixModeModelView();
        return false;
    }

    private static int FindBeforeStage(IReadOnlyList<CodeInstruction> body)
    {
        for (int index = 3; index < body.Count; index++)
            if (body[index].Calls(Stage) && body[index - 3].opcode == OpCodes.Ldarg_0 &&
                body[index - 2].LoadsConstant((int)EnumRenderStage.Before) && body[index - 1].opcode == OpCodes.Ldarg_1)
                return index - 3;
        throw new InvalidOperationException("Official world-loop Before-stage anchor changed; stereo simulation split was rejected.");
    }
    private static IEnumerable<CodeInstruction> WorldTranspiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var body = instructions.ToList();
        int before = FindBeforeStage(body);
        CheckShadowStages(body);
        Label renderOnly = generator.DefineLabel();
        body[before].labels.Add(renderOnly);
        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(OpenXrFramePolicy), nameof(OpenXrFramePolicy.IsRightEye)));
        yield return new CodeInstruction(OpCodes.Brtrue, renderOnly);
        for (int index = 0; index < body.Count; index++)
        {
            var instruction = body[index];
            if (IsShadowStageCall(body, index))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(OpenXrFramePolicy), nameof(OpenXrFramePolicy.RenderShadowStage));
            }
            yield return instruction;
        }
    }

    private static bool IsShadowStageCall(IReadOnlyList<CodeInstruction> body, int index) =>
        index >= 3 && body[index].Calls(Stage) &&
        body[index - 3].opcode == OpCodes.Ldarg_0 && body[index - 1].opcode == OpCodes.Ldarg_1 &&
        ShadowStages.Any(stage => body[index - 2].LoadsConstant((int)stage));

    private static readonly EnumRenderStage[] ShadowStages =
    [
        EnumRenderStage.ShadowFar, EnumRenderStage.ShadowFarDone,
        EnumRenderStage.ShadowNear, EnumRenderStage.ShadowNearDone,
    ];

    private static void CheckShadowStages(IReadOnlyList<CodeInstruction> body)
    {
        var callSites = Enumerable.Range(0, body.Count).Where(index => IsShadowStageCall(body, index)).ToArray();
        if (callSites.Length != ShadowStages.Length ||
            !callSites.Select((index, stage) => body[index - 2].LoadsConstant((int)ShadowStages[stage])).All(match => match))
            throw new InvalidOperationException("Official world-loop shadow-stage anchors changed.");
    }

}
