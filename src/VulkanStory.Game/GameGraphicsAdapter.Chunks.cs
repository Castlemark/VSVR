using VulkanStory.Render.Vulkan;
using Silk.NET.Vulkan;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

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
        if (!TryOpenChunkPipeline(handle, out var pipeline, out int textureCount)) return RefuseOpenChunkDraw();
        if (renderer.DrawNativeMeshMulti(pipeline!, handle, starts, sizes, groups, chunkTextures.AsSpan(0, textureCount)))
            RuntimeStats.drawCallsCount++;
        else RejectSceneDraw("chunk native multi-draw rejected");
        return true;
    }
    private bool TryOpenChunkPipeline(int handle, out NativePipeline? pipeline, out int textureCount)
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
        if (chunkTextures.Length < names.Length) { chunkTextures = new NativeTexture[names.Length]; chunkReads = new int[names.Length]; }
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
        chunkPipelineRequest.Blend = ChunkBlend(Math.Max(formats.ColorFormats.Length, 1));
        chunkPipelineRequest.DepthTest = chunkDepthTest;
        chunkPipelineRequest.DepthWrite = chunkDepthWrite;
        chunkPipelineRequest.Cull = chunkCull;
        chunkPipelineRequest.SamplesBoundDepth = sampledDepth;
        pipeline = NativeMeshPipelineFor(pass, program, formats, layout, chunkPipelineRequest, reuseDescription: true);
        if (pipeline == null) return false;
        for (int index = 0; index < names.Length; index++)
            chunkTextures[index] = chunkTextures[index] with { Sampler = pipeline.Sampler(names[index]) };
        if (!chunkPassOpen)
        {
            string name = NativeTargetPassName(chunkScopeName, chunkTarget);
            var request = StatedViewportPass(name, chunkTarget, chunkSlots, Array.Empty<int>(), PassFlags.AllowSplit, chunkPassRequest);
            if (!renderer.BeginNativePass(request, chunkReads.AsSpan(0, names.Length))) return false;
            chunkPassOpen = true;
        }
        textureCount = names.Length;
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
