using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using OpenTK.Graphics.OpenGL;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

/// <summary>Brackets original chunk pool draws with native terrain state and session motion inputs.</summary>
/// <remarks>Patch discovery and installation belong to startup. Callbacks use the committed routing predicate; game object identity remains in the integration assembly.</remarks>
internal static class ChunkConsumerPatches
{
    private const string Owner = "vulkanstory.routing.graphics-chunks";
    private static ProcessRuntime? runtime;
    private static readonly MethodInfo Pool = AccessTools.Method(typeof(MeshDataPoolManager), "Render",
        [typeof(Vec3d), typeof(string), typeof(EnumFrustumCullMode)])!;
    private static readonly MethodInfo Sampler = typeof(GL).GetMethod(nameof(GL.BindSampler), [typeof(int), typeof(int)])!;
    private static readonly (string Name, int Pools, int Samplers)[] Profile =
        [("OnRenderBefore", 1, 0), ("RenderShadow", 4, 0), ("RenderOpaque", 5, 9), ("RenderOIT", 3, 0), ("RenderAfterOIT", 1, 0)];
    private static readonly bool ProfileOpaquePools =
        Environment.GetEnvironmentVariable("VULKANSTORY_VULKAN_TERRAIN_DETAIL") == "1";

    private static MethodInfo Target(string name) => AccessTools.Method(typeof(ChunkRenderer), name, [typeof(float)]) ??
        throw new MissingMethodException(typeof(ChunkRenderer).FullName, name);
    private static void Check(MethodBase method, IReadOnlyList<CodeInstruction> body)
    {
        var route = Profile.Single(entry => entry.Name == method.Name);
        if (body.Count(instruction => instruction.Calls(Pool)) != route.Pools ||
            body.Count(instruction => instruction.Calls(Sampler)) != route.Samplers)
            throw new InvalidOperationException("Original terrain pool/sampler anchors changed: " + method.Name);
    }
    /// <summary>Creates the dormant patch group for this consumer path; validation and installation remain separate transaction steps.</summary>
    /// <param name="owner">Process runtime that owns this group and its session.</param>
    /// <returns>Validation, installation and removal callbacks for the startup transaction.</returns>
    /// <remarks>Binding or IL-anchor mismatches reject the group. Creating the group does not enable graphics routing.</remarks>
    internal static StartupPatchGroup CreateGroup(ProcessRuntime owner)
    {
        var harmony = new Harmony(Owner); bool attempted = false;
        return new StartupPatchGroup("graphics-scene-chunks", () =>
        {
            if (Pool == null || Sampler == null) throw new MissingMethodException("Original terrain pool/sampler overload is missing.");
            foreach (var route in Profile)
            {
                MethodInfo method = Target(route.Name);
                if (method.ReturnType != typeof(void) || method.GetMethodBody() == null) throw new MissingMethodException("Original chunk renderer changed.");
                Check(method, PatchProcessor.GetOriginalInstructions(method));
            }
        }, () =>
        {
            if (runtime != null) throw new InvalidOperationException("Chunk routing already has an owner.");
            runtime = owner; attempted = true;
            foreach (var route in Profile) harmony.Patch(Target(route.Name),
                transpiler: new HarmonyMethod(typeof(ChunkConsumerPatches), nameof(Transpiler)) { priority = Priority.First });
        }, () =>
        {
            if (!attempted) return;
            harmony.UnpatchAll(Owner);
            if (ReferenceEquals(runtime, owner)) runtime = null;
            attempted = false;
        });
    }
    private static readonly FieldInfo PassPools = AccessTools.Field(typeof(ChunkRenderer), nameof(ChunkRenderer.poolsByRenderPass))!;
    /// <summary>Index of the single RenderShadow pool call that draws the BlendNoCull (foliage) pass, or -1 when the anchor is absent.</summary>
    /// <remarks>The pass index is the constant loaded right after the nearest preceding <c>poolsByRenderPass</c> load.</remarks>
    internal static int FoliageShadowSite(IReadOnlyList<CodeInstruction> body)
    {
        int found = -1;
        for (int index = 0; index < body.Count; index++)
        {
            if (!body[index].Calls(Pool)) continue;
            int load = index - 1;
            while (load >= 0 && !body[load].LoadsField(PassPools)) load--;
            if (load < 0 || load + 1 >= index || !body[load + 1].LoadsConstant((int)EnumChunkRenderPass.BlendNoCull)) continue;
            if (found >= 0) return -1;
            found = index;
        }
        return found;
    }
    private static readonly MethodInfo Clear = AccessTools.Method(typeof(ClientPlatformAbstract), "ClearFrameBuffer", [typeof(EnumFrameBuffer)]);
    private static readonly MethodInfo[] SharedTraversal =
    [
        Pool, AccessTools.Method(typeof(MeshDataPool), nameof(MeshDataPool.FrustumCull)),
        AccessTools.Method(typeof(ModelDataPoolLocation), nameof(ModelDataPoolLocation.IsVisible)),
        Target("OnRenderBefore"), Target("RenderOpaque"), Target("RenderAfterOIT"),
        AccessTools.Method(typeof(SystemRenderSunMoon), "OnRenderFrame3D", [typeof(float)]),
        AccessTools.Method(typeof(ClientMain).Assembly.GetType("Vintagestory.Client.NoObf.SystemRenderSkyColor", true)!,
            "OnRenderFrame3D", [typeof(float)]),
        AccessTools.Method(typeof(ClientMain).Assembly.GetType("Vintagestory.Client.NoObf.SystemRenderNightSky", true)!,
            "OnRenderFrame3D", [typeof(float)]),
        AccessTools.Method(typeof(ClientPlatformWindows), "ClearFrameBuffer", [typeof(EnumFrameBuffer)])
    ];

    internal static bool StockTraversal()
    {
        foreach (var method in SharedTraversal)
            if (Harmony.GetPatchInfo(method)?.Owners.Any(owner => !Performance.PerformancePatchSet.IsOwnOwner(owner)) == true)
                return false;
        return true;
    }

    private static bool PrepareLiquidStage(ClientPlatformAbstract platform, EnumFrameBuffer kind, ChunkRenderer chunks)
    {
        if (kind == EnumFrameBuffer.LiquidDepth && Adapter()?.ConsumeLiquidStage(chunks) == true) return true;
        platform.ClearFrameBuffer(kind);
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod,
        ILGenerator generator)
    {
        var body = instructions.ToList(); Check(__originalMethod, body);
        if (__originalMethod.Name == "OnRenderBefore")
        {
            // Keep the atlas updates on both paths. The paired clear already
            // initialized both layers before either eye drew liquid geometry.
            int clear = body.FindIndex(i => i.Calls(Clear));
            var padding = AccessTools.Field(typeof(ChunkRenderer), "subPixelPaddingY");
            var pop = AccessTools.Method(typeof(ClientMain), "GlPopMatrix", Type.EmptyTypes);
            int start = body.FindIndex(i => i.StoresField(padding));
            int end = body.FindIndex(i => i.Calls(pop));
            int draw = body.FindIndex(i => i.Calls(Pool));
            if (clear >= 0 && clear < start && start < draw && draw < end && end + 1 < body.Count &&
                body.Count(i => i.Calls(Clear)) == 1 && body.Count(i => i.StoresField(padding)) == 1 &&
                body.Count(i => i.Calls(pop)) == 1 && !body.Any(i => i.blocks.Count != 0))
            {
                var done = generator.DefineLabel();
                var paired = generator.DeclareLocal(typeof(bool));
                body[end + 1].labels.Add(done);
                body.InsertRange(start + 1, [
                    new CodeInstruction(OpCodes.Ldloc, paired),
                    new CodeInstruction(OpCodes.Brtrue, done)
                ]);
                body[clear].opcode = OpCodes.Ldarg_0;
                body[clear].operand = null;
                body.InsertRange(clear + 1, [
                    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ChunkConsumerPatches), nameof(PrepareLiquidStage))),
                    new CodeInstruction(OpCodes.Stloc, paired)
                ]);
            }
        }
        int foliage = __originalMethod.Name == "RenderShadow" ? FoliageShadowSite(body) : -1;
        bool profilePools = ProfileOpaquePools && __originalMethod.Name == "RenderOpaque";
        int poolSite = 0;
        for (int index = 0; index < body.Count; index++)
        {
            var instruction = body[index];
            if (instruction.Calls(Pool))
            {
                var label = new CodeInstruction(OpCodes.Ldstr, "chunk-" + __originalMethod.Name);
                label.labels.AddRange(instruction.labels); instruction.labels.Clear();
                label.blocks.AddRange(instruction.blocks.Where(block => block.blockType != ExceptionBlockType.EndExceptionBlock));
                instruction.blocks.RemoveAll(block => block.blockType != ExceptionBlockType.EndExceptionBlock);
                yield return label;
                if (profilePools)
                    yield return new CodeInstruction(OpCodes.Ldstr, "chunk-RenderOpaque-pool-" + ++poolSite);
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(ChunkConsumerPatches),
                    profilePools ? nameof(RenderProfiledPool) :
                    index == foliage ? nameof(RenderShadowFoliagePool) : nameof(RenderPool));
            }
            else if (instruction.Calls(Sampler))
            { instruction.opcode = OpCodes.Call; instruction.operand = AccessTools.Method(typeof(ChunkConsumerPatches), nameof(ClearSampler)); }
            yield return instruction;
        }
    }
    internal static GameGraphicsAdapter? Adapter()
    {
        if (runtime?.Routing.RoutingEnabled != true) return null;
        if (ScreenManager.Platform is not ClientPlatformWindows platform || !runtime.TrySession(platform, out var session))
            throw new InvalidOperationException("Active terrain routing lost its session.");
        return session.Graphics;
    }
    private static void RenderPool(MeshDataPoolManager pool, Vec3d position, string uniform, EnumFrustumCullMode mode, string name)
        => RenderProfiledPool(pool, position, uniform, mode, name, null);

    private static void RenderProfiledPool(MeshDataPoolManager pool, Vec3d position, string uniform, EnumFrustumCullMode mode,
        string name, string? gpuLabel)
    {
        if (Adapter() is not { } graphics) { pool.Render(position, uniform, mode); return; }
        bool motion = graphics.BeginCameraMotionWrite();
        try
        {
            graphics.BeginChunkPool(name, gpuLabel);
            try
            {
                if (!graphics.TrySharedOpaquePool(pool, position, uniform, mode))
                    pool.Render(position, uniform, mode);
            }
            finally { graphics.EndChunkPool(); }
        }
        finally { if (motion) graphics.EndMotionWrite(); }
    }

    /// <summary>Set by the performance feature once it validated; until then the foliage site renders like every other pool.</summary>
    internal static volatile bool FoliageSkipArmed;
    private static void RenderShadowFoliagePool(MeshDataPoolManager pool, Vec3d position, string uniform, EnumFrustumCullMode mode, string name)
    {
        if (FoliageSkipArmed && mode == EnumFrustumCullMode.CullInstantShadowPassFar &&
            Performance.PerformancePatchSet.Current?.ShadowFarFoliage == true)
        {
            Interlocked.Increment(ref Performance.PerformanceCounters.ShadowFoliagePoolsSkipped);
            return;
        }
        RenderPool(pool, position, uniform, mode, name);
    }
    private static void ClearSampler(int unit, int sampler)
    { if (Adapter() is { } graphics) graphics.BindSampler(unit, sampler); else GL.BindSampler(unit, sampler); }
}
