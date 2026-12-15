using VulkanStory.Render.Vulkan;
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
    private MeshDataPoolManager? pendingOpaque;
    private int captureOpaqueProgram;
    private int rightLiquidTarget, liquidPools;
    private bool rightLiquidReady, drawingRightLiquid, rightLiquidFailed;
    private string? opaqueStatus;
    internal bool OpaqueLayerPending => pendingOpaque != null;

    internal void BeginOpaquePair(GameRenderSession session, string? replay)
    {
        opaqueSession = replay == null ? session : null;
        rightLiquidReady = false;
        rightLiquidTarget = liquidPools = 0;
        if (replay != null)
        {
            RequireDevice().ReleaseOpaqueViews();
            ReportOpaque("full stereo replay: " + replay);
        }
    }

    internal void EndOpaquePair()
    {
        opaqueSession = null;
        pendingOpaque = null;
    }

    private void ReportOpaque(string status)
    {
        if (opaqueStatus == status) return;
        opaqueStatus = status;
        platform!.Logger.Notification("VulkanStory: OpenXR terrain {0}", status);
    }

    internal bool TrySharedOpaquePool(MeshDataPoolManager pool, Vec3d position, string uniform, EnumFrustumCullMode mode)
    {
        if (opaqueSession is not { } session) return false;
        var renderer = RequireDevice();
        if (chunkScopeName == "chunk-OnRenderBefore" && renderer.TerrainEyeIndex == 0)
        {
            // Equal-size eyes reuse the raster framebuffer. Populate a private
            // right depth now, leaving both ordinary liquid passes in place.
            var liquid = ShaderPrograms.Chunkliquiddepth;
            if (!ReferenceEquals(ShaderProgramBase.CurrentShaderProgram, liquid) ||
                !ReferenceEquals(currentFramebuffer, platform!.FrameBuffers[(int)EnumFrameBuffer.LiquidDepth]) ||
                !session.StockLiquidPool(pool, liquidPools, out bool last) ||
                (liquidPools == 0 && !renderer.BeginRightLiquidDepth(liquid.ProgramId, chunkTarget, out rightLiquidTarget)))
            {
                opaqueSession = null;
                ReportOpaque("opaque pool replay: incompatible liquid prepass");
                return false;
            }
            int left = chunkTarget;
            rightLiquidFailed = false;
            try
            {
                chunkTarget = rightLiquidTarget;
                drawingRightLiquid = true;
                session.CollectRightTerrain(pool, position, uniform, mode, liquidDepth: true);
            }
            finally
            {
                drawingRightLiquid = false;
                chunkTarget = left;
                if (chunkPassOpen) { chunkPassOpen = false; renderer.EndNativePass(); }
            }
            liquidPools++;
            rightLiquidReady = last && !rightLiquidFailed;
            if (rightLiquidFailed)
            {
                opaqueSession = null;
                ReportOpaque("opaque pool replay: right liquid draw refused");
            }
            return false;
        }
        if (chunkScopeName != "chunk-RenderOpaque") return false;
        if (renderer.TerrainEyeIndex == 1)
        {
            if (!ReferenceEquals(pool, pendingOpaque)) return false;
            CompositeOpaque(1);
            pendingOpaque = null;
            return true;
        }
        // One stock opaque atlas per pair; other pools retain their ordinary order.
        if (pendingOpaque != null || !session.IsStockOpaquePool(pool)) return false;
        if (!rightLiquidReady || renderer.RightLiquidDepth == 0)
        {
            ReportOpaque("opaque pool replay: missing right liquid depth");
            return false;
        }
        var program = ShaderProgramBase.CurrentShaderProgram;
        if (mode != EnumFrustumCullMode.CullNormal || program == null ||
            !ReferenceEquals(program, ShaderPrograms.Chunkopaque) || !chunkDepthTest || !chunkDepthWrite ||
            currentFramebuffer == null || !ReferenceEquals(currentFramebuffer, platform!.FrameBuffers[0]) ||
            !StockOpaqueBlend() ||
            !renderer.PrepareOpaqueViews(program.ProgramId, chunkTarget, chunkSlots, out int stereo, out int target))
        {
            ReportOpaque("opaque pool replay: incompatible program, state or framebuffer");
            return false;
        }
        captureOpaqueProgram = program.ProgramId;
        try
        {
            pool.Render(position, uniform, mode);
            session.CollectRightTerrain(pool, position, uniform, mode);
        }
        finally { captureOpaqueProgram = 0; }
        if (renderer.OpaqueBatchCount == 0) return true;
        int scene = chunkTarget;
        var previous = session.Temporal.RightBeforeAdvance;
        try
        {
            chunkTarget = target;
            for (int i = 0; i < renderer.OpaqueBatchCount; i++)
            {
                var batch = renderer.OpaqueBatchAt(i);
                if (!TryOpenChunkPipeline(batch.Mesh, out var pipeline, out int textures, stereo))
                    throw new InvalidOperationException("Could not open multiview opaque terrain pipeline");
                renderer.BindOpaqueViews(pipeline!, program.ProgramId, batch, session.RightTerrainView,
                    session.RightTerrainProjection, previous.CameraMatrixOrigin, previous.GetProjection(EnumTemporalView.World));
                if (!renderer.DrawNativeMeshMulti(pipeline!, batch.Mesh, batch.Starts, batch.Sizes, batch.Count,
                    chunkTextures.AsSpan(0, textures), batch.Masks.AsSpan(0, batch.Count)))
                    throw new InvalidOperationException("Multiview opaque draw: " + renderer.NativeDrawRefusal);
                RuntimeStats.drawCallsCount++;
            }
        }
        finally
        {
            chunkTarget = scene;
            if (chunkPassOpen) { chunkPassOpen = false; renderer.EndNativePass(); }
        }
        CompositeOpaque(0);
        pendingOpaque = pool;
        if (opaqueStatus != "multiview")
        {
            opaqueStatus = "multiview";
            int both = 0, left = 0, right = 0;
            for (int i = 0; i < renderer.OpaqueBatchCount; i++)
            {
                var batch = renderer.OpaqueBatchAt(i);
                foreach (uint mask in batch.Masks.AsSpan(0, batch.Count))
                {
                    if (mask == 3) both++;
                    else if (mask == 1) left++;
                    else right++;
                }
            }
            platform!.Logger.Notification("VulkanStory: OpenXR opaque multiview viewMask=3 indirect calls={0}; ranges both={1}, left-only={2}, right-only={3}; remaining pools replay",
                renderer.OpaqueBatchCount, both, left, right);
        }
        return true;
    }

    private bool StockOpaqueBlend()
    {
        if (!chunkBlend) return true;
        var standard = AttachmentBlend.Default;
        standard.Enabled = true;
        var replace = standard;
        replace.SrcColor = replace.SrcAlpha = BlendFactor.One;
        replace.DstColor = replace.DstAlpha = BlendFactor.Zero;
        for (int slot = 0; slot < 5; slot++)
        {
            if ((chunkSlots & (1u << slot)) == 0) continue;
            var blend = Stated.AttachmentFor(chunkTarget, slot);
            blend.Enabled = true;
            if (!blend.Equals(standard) && !blend.Equals(replace)) return false;
        }
        return true;
    }

    private void CompositeOpaque(int eye)
    {
        var renderer = RequireDevice();
        var pass = StatedViewportPass("opaque-layer", chunkTarget, chunkSlots, [], PassFlags.AllowSplit);
        renderer.CompositeOpaqueLayer(pass, eye, ChunkBlend(renderer.NativeTargetFormats(chunkTarget, chunkSlots)!.ColorFormats.Length));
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
        if (captureOpaqueProgram != 0)
        {
            renderer.CaptureOpaqueRanges(captureOpaqueProgram, handle, starts, sizes, groups, renderer.TerrainEyeIndex);
            return true;
        }
        if (!TryOpenChunkPipeline(handle, out var pipeline, out int textureCount))
        {
            if (!drawingRightLiquid) return RefuseOpenChunkDraw();
            // Never fall through to a generic draw into the current (left) target.
            rightLiquidFailed = true;
            return true;
        }
        if (renderer.DrawNativeMeshMulti(pipeline!, handle, starts, sizes, groups, chunkTextures.AsSpan(0, textureCount)))
            RuntimeStats.drawCallsCount++;
        else if (drawingRightLiquid) rightLiquidFailed = true;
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
        textureCount = names.Length + (stereo == 0 ? 0 : 1);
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
        // Pass zero enables blending even for solid terrain. Store the raw fragment
        // (including source alpha); only CompositeOpaque blends against the scene.
        chunkPipelineRequest.Blend = stereo == 0 ? ChunkBlend(Math.Max(formats.ColorFormats.Length, 1))
            : renderer.OpaqueLayerWrites;
        chunkPipelineRequest.DepthTest = chunkDepthTest;
        chunkPipelineRequest.DepthWrite = chunkDepthWrite;
        chunkPipelineRequest.Cull = chunkCull;
        chunkPipelineRequest.SamplesBoundDepth = sampledDepth;
        if (stereo == 0)
            pipeline = NativeMeshPipelineFor(pass, program, formats, layout, chunkPipelineRequest, reuseDescription: true);
        else
        {
            chunkPipelineRequest.ProgramId = stereo;
            chunkPipelineRequest.PassName = "chunkopaque-stereo";
            chunkPipelineRequest.Targets = formats;
            chunkPipelineRequest.VertexLayoutId = layout;
            pipeline = renderer.RequestNativePipeline(chunkPipelineRequest, out _, true);
        }
        if (pipeline == null) return false;
        for (int index = 0; index < names.Length; index++)
            chunkTextures[index] = chunkTextures[index] with { Sampler = pipeline.Sampler(names[index]) };
        if (stereo != 0)
        {
            chunkReads[names.Length] = renderer.RightLiquidDepth;
            chunkTextures[names.Length] = new(pipeline.Sampler("rightLiquidDepth"), renderer.RightLiquidDepth);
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
        AttachmentBlend[] source = Stated.BlendFor(chunkTarget, count);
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
