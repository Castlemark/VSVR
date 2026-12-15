using VulkanStory.Render.Vulkan;
using System.Diagnostics;
using HarmonyLib;
using VulkanStory.Render.Vulkan.Vr;
using Silk.NET.Vulkan;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;

namespace VulkanStory.Game;

// Retained chunk pool scope and deferred first-draw pass opening.
internal sealed partial class GameGraphicsAdapter
{
    private bool chunkScopeActive, chunkPassOpen;
    private SceneDrawCategory previousChunkDrawCategory;
    private string chunkScopeName = "";
    private VulkanDevice.GpuSection chunkGpuSection;
    private int chunkTarget;
    private uint chunkSlots;
    private bool chunkBlend, chunkDepthTest, chunkDepthWrite;
    private CullModeFlags chunkCull;
    private readonly Dictionary<string, NativeMeshPass> chunkPasses = new(StringComparer.Ordinal);
    private readonly NativePipelineDescription chunkPipelineRequest = new();
    private readonly NativePassDescription chunkPassRequest = new();
    private NativeTexture[] chunkTextures = [];
    private int[] chunkReads = [];
    private AttachmentBlend[]? chunkBlendSource;
    private AttachmentBlend[] chunkBlendCopy = [];
    private bool chunkBlendCopyEnabled;
    private GameRenderSession? opaqueSession;
    private readonly Queue<(MeshDataPoolManager Pool, string Scope, int Program, int Layer)> pendingTerrain = new();
    private int terrainLayers;
    private static class StockPool
    {
        internal static readonly AccessTools.FieldRef<MeshDataPoolManager, List<MeshDataPool>> Pools =
            AccessTools.FieldRefAccess<MeshDataPoolManager, List<MeshDataPool>>("pools");
        internal static readonly AccessTools.FieldRef<MeshDataPoolManager, FrustumCulling> Culler =
            AccessTools.FieldRefAccess<MeshDataPoolManager, FrustumCulling>("frustumCuller");
        internal static readonly AccessTools.FieldRef<MeshDataPool, List<ModelDataPoolLocation>> Parts =
            AccessTools.FieldRefAccess<MeshDataPool, List<ModelDataPoolLocation>>("poolLocations");
        internal static readonly AccessTools.FieldRef<MeshDataPool, Vec3i> Origin =
            AccessTools.FieldRefAccess<MeshDataPool, Vec3i>("poolOrigin");
        internal static readonly AccessTools.FieldRef<MeshDataPool, MeshRef> Mesh =
            AccessTools.FieldRefAccess<MeshDataPool, MeshRef>("modelRef");
        internal static readonly AccessTools.FieldRef<MeshDataPool, int> Dimension =
            AccessTools.FieldRefAccess<MeshDataPool, int>("dimensionId");
    }
    private int liquidPools;
    private bool stockTerrain;
    private bool rightLiquidReady, liquidReplay, rightLiquidSelected, liquidOrderChanged;
    private readonly HashSet<string> terrainReports = new();
    private readonly HashSet<(string Scope, int Pass)> sharedPasses = new();
    internal bool OpaqueLayerPending => pendingTerrain.Count != 0 || liquidOrderChanged || primaryStage == PrimaryStage.Rejected || pairedPools.Count != 0;
    internal struct StereoWork
    {
        internal long CullTicks, EntityTicks, TerrainBatches, DepthBatches, EntityDraws, MatchedEntities,
            EntityReplays, TerrainReplays, SolidDraws, ResolvedLayers, OitPools, AfterOitPools,
            MotionPools, ShadowPools, Parts, Commands, LumaBypasses, FxaaPasses, OrderedBodies, ChangedBodies, MissingBodies,
            EmptySchedules, LocalBodies;
    }
    internal StereoWork PairWork;

    internal void BeginOpaquePair(GameRenderSession session, string? replay)
    {
        PairWork = default;
        ResetPrimaryPair();
        replay = BeginStereoMods(replay);
        opaqueSession = replay == null ? session : null;
        stockTerrain = opaqueSession != null && ChunkConsumerPatches.StockTraversal();
        if (opaqueSession != null && !stockTerrain) ReportOpaque("terrain replay: patched stock traversal");
        RequireDevice().BeginEntityPair();
        rightLiquidReady = liquidReplay = rightLiquidSelected = liquidOrderChanged = false;
        RequireDevice().ResetLiquidPair();
        liquidPools = terrainLayers = 0;
        if (replay != null)
        {
            RequireDevice().ReleaseOpaqueViews();
            ReportOpaque("full stereo replay: " + replay);
        }
    }

    internal void EndOpaquePair()
    {
        ResetPrimaryPair();
        EndStereoMods();
        opaqueSession = null;
        pendingTerrain.Clear();
        pendingEntities.Clear();
        scheduledBodies.Clear();
        RequireDevice().ReserveEntityPrefix = false;
        RequireDevice().TrimTerrainLayers(terrainLayers);
    }

    private void ReportOpaque(string status)
    {
        if (!terrainReports.Add(status)) return;
        platform!.Logger.Notification("VulkanStory: OpenXR terrain {0}", status);
    }

    internal bool TrySharedOpaquePool(MeshDataPoolManager pool, Vec3d position, string uniform, EnumFrustumCullMode mode)
    {
        if (!stockTerrain || opaqueSession is not { } session) return false;
        if (chunkScopeName == "chunk-RenderShadow")
        {
            if (XrRuntime.ProfileTimedRun) PairWork.ShadowPools++;
            return false;
        }
        bool shared = TryStereoPool(session, pool, position, uniform, mode);
        if (!shared && XrRuntime.ProfileTimedRun)
        {
            PairWork.TerrainReplays++;
            switch (chunkScopeName)
            {
                case "chunk-RenderOIT": PairWork.OitPools++; break;
                case "chunk-RenderAfterOIT": PairWork.AfterOitPools++; break;
                case "chunk-liquid-motion": PairWork.MotionPools++; break;
            }
        }
        return shared;
    }

    internal bool ConsumeLiquidStage(ChunkRenderer chunks)
    {
        if (!stockTerrain || opaqueSession == null || !rightLiquidReady || rightLiquidSelected ||
            RequireDevice().TerrainEyeIndex != 1 || liquidPools != chunks.textureIds.Length ||
            !Stated.DepthTest || !Stated.DepthWrite || Stated.ScissorEnabled ||
            Stated.DrawBuffers(CurrentTargetId) != 0 || ShaderProgramBase.CurrentShaderProgram != null ||
            !ReferenceEquals(currentFramebuffer, platform!.FrameBuffers[(int)EnumFrameBuffer.LiquidDepth])) return false;

        var pools = chunks.poolsByRenderPass[4];
        int count = 0;
        foreach (var entry in pendingTerrain)
        {
            if (count == liquidPools) break;
            if (entry.Scope != "chunk-OnRenderBefore" || entry.Program != ShaderPrograms.Chunkliquiddepth.ProgramId ||
                !ReferenceEquals(entry.Pool, pools[count])) return false;
            count++;
        }
        if (count != liquidPools || !RequireDevice().UseRightLiquidLayer(CurrentTargetId, pairedClear: true)) return false;
        Viewport(currentFramebuffer!.Width, currentFramebuffer.Height);
        while (count-- > 0) pendingTerrain.Dequeue();
        rightLiquidSelected = true;
        ReportOpaque("paired liquid stage: selected right depth without redundant clear, shader or pool replay");
        return true;
    }

    private bool TryStereoPool(GameRenderSession session, MeshDataPoolManager pool, Vec3d position, string uniform, EnumFrustumCullMode mode)
    {
        var renderer = RequireDevice();
        var program = ShaderProgramBase.CurrentShaderProgram;
        if (renderer.TerrainEyeIndex == 1)
        {
            if (!pendingTerrain.TryPeek(out var next) || next.Scope != chunkScopeName ||
                !ReferenceEquals(next.Pool, pool))
            {
                if (chunkScopeName == "chunk-OnRenderBefore")
                {
                    liquidOrderChanged |= rightLiquidSelected;
                    rightLiquidReady = false;
                }
                return false;
            }
            pendingTerrain.Dequeue();
            if (next.Layer == DirectPrimary)
            {
                var state = pairedPools.Dequeue();
                if (primaryStage != PrimaryStage.Right || background.Count != 0 || renderer.PrimaryPasses != primarySerial ||
                    state.Slots != chunkSlots || state.Cull != chunkCull ||
                    !state.Blend.AsSpan().SequenceEqual(ChunkBlend(state.Blend.Length)) ||
                    !rightLiquidSelected || program?.ProgramId != next.Program ||
                    !ReferenceEquals(currentFramebuffer, platform!.FrameBuffers[0]) ||
                    !chunkDepthWrite || !chunkDepthTest || mode != EnumFrustumCullMode.CullNormal)
                    RejectPrimaryPair("terrain dispatch");
                else
                {
                    if (pairedPools.Count == 0 && pendingEntities.Count != 0) renderer.StartRightPrefix();
                    ReportOpaque("direct stereo primary: both eyes consumed stock terrain");
                }
                return true;
            }
            if (next.Scope == "chunk-OnRenderBefore")
            {
                if (rightLiquidReady && program?.ProgramId == next.Program && chunkDepthTest && chunkDepthWrite &&
                    mode == EnumFrustumCullMode.CullNormal && renderer.UseRightLiquidLayer(chunkTarget))
                {
                    rightLiquidSelected = true;
                    return true;
                }
                // A completed layer has no prefix to replay into after a late
                // divergence. Withhold this pair rather than mix both orders.
                liquidOrderChanged |= rightLiquidSelected;
                rightLiquidReady = false;
                return false;
            }
            if (!rightLiquidReady && next.Scope is "chunk-RenderOpaque" or "chunk-RenderAfterOIT") return false;
            if (program?.ProgramId == next.Program && (next.Layer < 0 || TryCompositeOpaque(next.Layer, 1)))
                return true;
            ReportOpaque($"{chunkScopeName} right-eye replay: program or target changed (slots {chunkSlots:X})");
            return false;
        }
        // Neither the right opaque/entity depth nor its prior OIT contributions
        // exist here. A nearest-fragment layer would lose overlapping surfaces.
        if (chunkScopeName == "chunk-RenderOIT")
        {
            ReportOpaque("OIT pass replay: per-eye scene depth and overlapping blend contributions");
            return false;
        }
        bool depth = chunkScopeName == "chunk-OnRenderBefore";
        bool motion = chunkScopeName == "chunk-liquid-motion";
        if (!depth && !motion && chunkScopeName is not ("chunk-RenderOpaque" or "chunk-RenderAfterOIT")) return false;
        int pass = session.StockTerrainPass(pool);
        bool last = false;
        int liquidTarget = 0;
        if (depth && (liquidReplay || program == null || !ReferenceEquals(program, ShaderPrograms.Chunkliquiddepth) ||
            !session.StockLiquidPool(pool, liquidPools, out last) ||
            chunkSlots != 0 || !renderer.BeginLiquidPool(chunkTarget, out liquidTarget)))
        {
            liquidReplay = true;
            rightLiquidReady = false;
            ReportOpaque("liquid depth pass replay: incompatible stock prepass");
            return false;
        }
        if (!depth && !motion && (!rightLiquidReady || !renderer.LiquidDepthReady))
        {
            ReportOpaque("terrain color replay: missing right liquid depth");
            return false;
        }
        bool stock = depth || (motion ? ReferenceEquals(program, liquidMotionShader) :
            ReferenceEquals(program, ShaderPrograms.Chunkopaque) || ReferenceEquals(program, ShaderPrograms.Chunktopsoil));
        bool direct = chunkScopeName == "chunk-RenderOpaque" && primaryStage is (PrimaryStage.Background or PrimaryStage.Terrain) && background.Count > 0 &&
            renderer.PrimaryPasses == primarySerial && renderer.CanPairPrimary(chunkTarget);
        if (!depth && !direct && !StockOpaqueBlend())
        {
            ReportOpaque($"{chunkScopeName} pass {pass} replay: overlapping blended fragments require scene order");
            return false;
        }
        if (pass < 0 || mode != EnumFrustumCullMode.CullNormal || program == null || !stock ||
            !chunkDepthTest || !chunkDepthWrite || currentFramebuffer == null ||
            !ReferenceEquals(currentFramebuffer, platform!.FrameBuffers[depth ? (int)EnumFrameBuffer.LiquidDepth : 0]) ||
            !renderer.PrepareOpaqueViews(program.ProgramId, chunkTarget, chunkSlots, out int stereo))
        {
            if (depth) { liquidReplay = true; rightLiquidReady = false; }
            ReportOpaque($"{chunkScopeName} pass {pass} replay: incompatible program, culling, depth, blend or framebuffer");
            return false;
        }
        long start = XrRuntime.ProfileTimedRun ? Stopwatch.GetTimestamp() : 0;
        if (uniform != "origin" || !CollectStereoPool(session, renderer, pool, position))
        {
            if (depth) { liquidReplay = true; rightLiquidReady = false; }
            ReportOpaque($"{chunkScopeName} pool replay: custom transform or mesh");
            return false;
        }
        if (XrRuntime.ProfileTimedRun) PairWork.CullTicks += Stopwatch.GetTimestamp() - start;
        if (depth) { liquidPools++; rightLiquidReady = last; }
        if (renderer.OpaqueBatchCount == 0)
        {
            pendingTerrain.Enqueue((pool, chunkScopeName, program.ProgramId, -1));
            return true;
        }
        int layer = direct ? DirectPrimary : depth ? -1 : terrainLayers;
        int scene = chunkTarget;
        int destination = liquidTarget;
        if (direct)
        {
            destination = renderer.StereoPrimaryTarget;
            bool first = primaryStage == PrimaryStage.Background;
            primaryStage = PrimaryStage.Terrain;
            if (first && session.CanPairEntityDepth) BeginStockBodies(session);
            pairedPools.Enqueue((chunkSlots, chunkCull, ChunkBlend(renderer.NativeTargetFormats(scene, chunkSlots)!.ColorFormats.Length)));
        }
        else if (!depth)
        {
            if (!renderer.TryAcquireTerrainLayer(layer, scene, chunkSlots, out destination))
            {
                ReportOpaque($"{chunkScopeName} pool replay: stereo allocation failed");
                return false;
            }
            terrainLayers++;
        }
        try
        {
            using var timing = XrRuntime.ProfileTimedRun
                ? renderer.BeginGpuSection(depth ? "xr_mv_liquid" : "xr_mv_terrain") : default;
            if (XrRuntime.ProfileTimedRun)
            {
                if (depth) PairWork.DepthBatches += renderer.OpaqueBatchCount;
                else PairWork.TerrainBatches += renderer.OpaqueBatchCount;
            }
            chunkTarget = destination;
            for (int i = 0; i < renderer.OpaqueBatchCount; i++)
            {
                var batch = renderer.OpaqueBatchAt(i);
                if (!TryOpenChunkPipeline(batch.Mesh, out var pipeline, out int textures, stereo))
                    throw new InvalidOperationException("Could not open multiview opaque terrain pipeline");
                renderer.BindOpaqueViews(pipeline!, program.ProgramId, batch, session.RightWorld);
                if (!renderer.DrawTerrainBatch(pipeline!, batch, chunkTextures.AsSpan(0, textures)))
                    throw new InvalidOperationException("Multiview opaque draw: " + renderer.NativeDrawRefusal);
                RuntimeStats.drawCallsCount++;
            }
        }
        finally
        {
            chunkTarget = scene;
            if (chunkPassOpen) { chunkPassOpen = false; renderer.EndNativePass(); }
        }
        if (!depth && !direct && !TryCompositeOpaque(layer, 0))
        {
            ReportOpaque($"{chunkScopeName} pool replay: left target changed (slots {chunkSlots:X})");
            return false;
        }
        pendingTerrain.Enqueue((pool, chunkScopeName, program.ProgramId, layer));
        if (sharedPasses.Add((chunkScopeName, pass)))
        {
            int both = 0, left = 0, right = 0;
            for (int i = 0; i < renderer.OpaqueBatchCount; i++)
            {
                var batch = renderer.OpaqueBatchAt(i);
                foreach (var command in batch.Commands.AsSpan(0, batch.Count))
                {
                    uint mask = command.FirstInstance;
                    if (mask == 3) both++;
                    else if (mask == 1) left++;
                    else right++;
                }
            }
            platform!.Logger.Notification("VulkanStory: OpenXR {0} {1} pass {2} multiview viewMask=3 indirect calls={3}; ranges both={4}, left-only={5}, right-only={6}",
                chunkScopeName, program.PassName, pass, renderer.OpaqueBatchCount, both, left, right);
        }
        return true;
    }

    private bool CollectStereoPool(GameRenderSession session, VulkanDevice renderer, MeshDataPoolManager manager, Vec3d position)
    {
        var pools = StockPool.Pools(manager);
        foreach (var pool in pools)
            if (StockPool.Dimension(pool) != 0 || StockPool.Parts(pool).Count > 0 &&
                (StockPool.Mesh(pool) is not VAO { Disposed: false } vao || vao.VaoId == 0 || StockPool.Origin(pool) == null))
                return false;

        renderer.BeginTerrainCapture();
        var left = StockPool.Culler(manager);
        var right = session.BeginPairedTerrain(left);
        try
        {
            foreach (var pool in pools)
            {
                VulkanDevice.OpaqueBatch? batch = null;
                pool.indicesGroupsCount = pool.RenderedTriangles = pool.AllocatedTris = 0;
                var parts = StockPool.Parts(pool);
                foreach (var part in parts)
                {
                    uint mask = Performance.TerrainOcclusionCull.VisibleEyes(part, left, right);
                    int size = part.IndicesEnd - part.IndicesStart;
                    pool.AllocatedTris += size / 3;
                    if (mask == 0) continue;
                    if (batch == null)
                    {
                        var origin = StockPool.Origin(pool);
                        batch = renderer.BeginTerrainMesh(MeshHandle((VAO)StockPool.Mesh(pool)),
                            (float)(origin.X - position.X), (float)(origin.Y - position.Y), (float)(origin.Z - position.Z), parts.Count);
                    }
                    batch.Add(part.IndicesStart, size, mask);
                    // Stock bookkeeping remains per part, independent of Vulkan coalescing.
                    int group = pool.indicesGroupsCount++;
                    long offset = (long)part.IndicesStart * sizeof(uint);
                    pool.indicesStartsByte[group * 2] = (int)offset;
                    pool.indicesStartsByte[group * 2 + 1] = (int)(offset >> 32);
                    pool.indicesSizes[group] = size;
                    pool.RenderedTriangles += size / 3;
                }
                if (batch != null && XrRuntime.ProfileTimedRun)
                {
                    PairWork.Parts += pool.indicesGroupsCount;
                    PairWork.Commands += batch.Count;
                }
            }
        }
        finally { session.EndPairedTerrain(); }
        return true;
    }

    private bool StockOpaqueBlend()
    {
        if (!chunkBlend) return true;
        // chunkopaque tests a modified alpha (including wind and LOD), not
        // outColor.a == 1. Topsoil writes rgbaFog.a and the MRTs have their
        // own alpha. Only replacement can discard the earlier depth winners.
        var replace = AttachmentBlend.Default;
        replace.Enabled = true;
        replace.SrcColor = replace.SrcAlpha = BlendFactor.One;
        replace.DstColor = replace.DstAlpha = BlendFactor.Zero;
        for (int slot = 0; slot < 5; slot++)
        {
            if ((chunkSlots & (1u << slot)) == 0) continue;
            var blend = Stated.AttachmentFor(chunkTarget, slot);
            blend.Enabled = true;
            if (blend.WriteMask != 0 && !blend.Equals(replace)) return false;
        }
        return true;
    }

    private bool TryCompositeOpaque(int layer, int eye)
    {
        var renderer = RequireDevice();
        if (renderer.NativeTargetFormats(chunkTarget, chunkSlots) is not { } formats) return false;
        var pass = StatedViewportPass("opaque-layer", chunkTarget, chunkSlots, [], PassFlags.AllowSplit);
        bool resolved = renderer.TryCompositeOpaqueLayer(layer, pass, eye, ChunkBlend(Math.Max(1, formats.ColorFormats.Length)));
        if (resolved && XrRuntime.ProfileTimedRun) PairWork.ResolvedLayers++;
        return resolved;
    }

    /// <summary>Captures target/write-mask and fixed draw state for a named terrain pool; native pass opening is deferred to its first draw.</summary>
    /// <param name="name">Retained terrain pool/pass name.</param>
    /// <param name="gpuLabel">Optional GPU-only label scoped to this pool call.</param>
    internal void BeginChunkPool(string name, string? gpuLabel = null)
    {
        RequireDevice();
        if (chunkScopeActive) throw new InvalidOperationException("Recursive terrain pool draw.");
        chunkScopeActive = true; chunkPassOpen = false; chunkScopeName = name;
        chunkTarget = CurrentTargetId; chunkSlots = Stated.DrawBuffers(chunkTarget);
        int motion = FrameState.MotionAttachment;
        if (currentFramebuffer != null && ReferenceEquals(currentFramebuffer, platform!.FrameBuffers[0]) && motion is >= 0 and < 32)
            // BeginMotionWrite owns the exact mask, including a liquid motion-only redraw.
            if (!FrameState.MotionWriteActive) chunkSlots = (1u << motion) - 1u;
        chunkBlend = Stated.BlendEnabled; chunkDepthTest = Stated.DepthTest;
        chunkDepthWrite = Stated.DepthWrite; chunkCull = Stated.CullMode;
        if (gpuLabel == null) RequireDevice().GpuMark(name);
        else chunkGpuSection = RequireDevice().BeginGpuSection(gpuLabel);
        previousChunkDrawCategory = RequireDevice().SceneDrawCategory;
        RequireDevice().SceneDrawCategory = SceneDrawCategory.Terrain;
    }
    /// <summary>Closes an opened native terrain pass and clears its enclosing pool scope.</summary>
    internal void EndChunkPool()
    {
        if (!chunkScopeActive) return;
        RequireDevice().SceneDrawCategory = previousChunkDrawCategory;
        chunkScopeActive = false;
        if (chunkPassOpen) { chunkPassOpen = false; RequireDevice().EndNativePass(); }
        chunkGpuSection.Dispose();
        chunkGpuSection = default;
        chunkScopeName = "";
    }
    private bool TryDrawChunkPoolNative(VAO vao, int[] starts, int[] sizes, int groups)
    {
        var renderer = RequireDevice();
        if (!chunkScopeActive || vao.VaoId == 0 || vao.Disposed) return false;
        int handle = MeshHandle(vao);
        if (!TryOpenChunkPipeline(handle, out var pipeline, out int textureCount))
            return RefuseOpenChunkDraw();
        if (renderer.DrawNativeMeshMulti(pipeline!, handle, starts, sizes, groups, chunkTextures.AsSpan(0, textureCount)))
            RuntimeStats.drawCallsCount++;
        else RejectSceneDraw("chunk native multi-draw rejected");
        return true;
    }
    private bool TryOpenChunkPipeline(int handle, out NativePipeline? pipeline, out int textureCount, int stereo = 0)
    {
        var renderer = RequireDevice();
        pipeline = null; textureCount = 0;
        ShaderProgramBase? program = ShaderProgramBase.CurrentShaderProgram;
        if (program == null || program.ProgramId <= 0) return false;
        int layout = renderer.NativeMeshLayoutId(handle);
        RenderTargetFormats? formats = renderer.NativeTargetFormats(chunkTarget, chunkSlots);
        if (layout < 0 || formats == null) return false;
        if (!worldSamplerNames.TryGetValue(program.ProgramId, out var names))
            worldSamplerNames.Add(program.ProgramId, names = renderer.SamplerNamesOf(program.ProgramId));
        bool sampleLiquid = stereo != 0 && program.PassName is "chunkopaque" or "chunktopsoil";
        textureCount = names.Length + (sampleLiquid ? 1 : 0);
        if (chunkTextures.Length < textureCount) { chunkTextures = new NativeTexture[textureCount]; chunkReads = new int[textureCount]; }
        bool sampledDepth = false;
        int depth = renderer.NativeFramebufferDepthTexture(chunkTarget);
        for (int index = 0; index < names.Length; index++)
        {
            int texture = programTextures.GetValueOrDefault((program.ProgramId, names[index]));
            SamplerState? sampling = null;
            if (program.customSamplers.TryGetValue(names[index], out int sampler) && renderer.TryNativeSamplerState(sampler, out var state)) sampling = state;
            sampledDepth |= texture > 0 && texture == depth && !chunkDepthWrite;
            chunkTextures[index] = new NativeTexture(NativeSamplerSlot.None, texture, sampling); chunkReads[index] = texture;
        }
        if (!chunkPasses.TryGetValue(program.PassName, out var pass))
            chunkPasses.Add(program.PassName, pass = new NativeMeshPass(program.PassName, [], []));
        // Only replacement-compatible pools reach the nearest-fragment layer.
        chunkPipelineRequest.Blend = stereo == 0 || chunkTarget == renderer.StereoPrimaryTarget
            ? ChunkBlend(Math.Max(formats.ColorFormats.Length, 1))
            : chunkScopeName == "chunk-OnRenderBefore" ? [] : renderer.OpaqueLayerWrites;
        chunkPipelineRequest.DepthTest = chunkDepthTest;
        chunkPipelineRequest.DepthWrite = chunkDepthWrite;
        chunkPipelineRequest.Cull = chunkCull;
        chunkPipelineRequest.SamplesBoundDepth = sampledDepth;
        if (stereo == 0)
            pipeline = NativeMeshPipelineFor(pass, program, formats, layout, chunkPipelineRequest, reuseDescription: true);
        else
        {
            chunkPipelineRequest.ProgramId = stereo;
            chunkPipelineRequest.PassName = program.PassName + "-stereo";
            chunkPipelineRequest.Targets = formats;
            chunkPipelineRequest.VertexLayoutId = layout;
            pipeline = renderer.RequestNativePipeline(chunkPipelineRequest, out _, true);
        }
        if (pipeline == null) return false;
        for (int index = 0; index < names.Length; index++)
            chunkTextures[index] = chunkTextures[index] with { Sampler = pipeline.Sampler(names[index]) };
        if (sampleLiquid)
        {
            chunkReads[names.Length] = renderer.StereoLiquidDepth;
            chunkTextures[names.Length] = new(pipeline.Sampler("rightLiquidDepth"), renderer.StereoLiquidDepth, RightEye: true);
        }
        if (!chunkPassOpen)
        {
            string name = NativeTargetPassName(chunkScopeName, chunkTarget);
            var request = StatedViewportPass(name, chunkTarget, chunkSlots, Array.Empty<int>(), PassFlags.AllowSplit, chunkPassRequest);
            if (!renderer.BeginNativePass(request, chunkReads.AsSpan(0, textureCount))) return false;
            chunkPassOpen = true;
        }
        return true;
    }
    /// <summary>
    /// The stated blend of the pool's target with every attachment's enable taken from the pool
    /// scope. The copy is reused while the stated snapshot and the scope's enable are the same;
    /// a pipeline description keeps the array it was given, so a change builds a new copy and
    /// never writes into one already handed out.
    /// </summary>
    private AttachmentBlend[] ChunkBlend(int count)
    {
        int target = chunkTarget == RequireDevice().StereoPrimaryTarget ? CurrentTargetId : chunkTarget;
        AttachmentBlend[] source = Stated.BlendFor(target, count);
        if (ReferenceEquals(source, chunkBlendSource) && chunkBlendCopyEnabled == chunkBlend) return chunkBlendCopy;
        var copy = source.ToArray();
        for (int index = 0; index < copy.Length; index++) copy[index].Enabled = chunkBlend;
        chunkBlendSource = source; chunkBlendCopyEnabled = chunkBlend; chunkBlendCopy = copy;
        return copy;
    }
    private bool RefuseOpenChunkDraw()
    {
        if (chunkPassOpen) RejectSceneDraw("chunk scope refused a subsequent draw");
        return chunkPassOpen;
    }
}
