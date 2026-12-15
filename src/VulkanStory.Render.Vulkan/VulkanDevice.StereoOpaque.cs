using Silk.NET.Vulkan;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private readonly Dictionary<int, ShaderProgramDefinition> stereoOpaqueSources = new();
    private readonly Dictionary<int, int> stereoOpaquePrograms = new();
    private int layerProgram, layeredTarget;
    private int rightLiquidTarget;
    internal int RightLiquidDepth { get; private set; }
    private int[] layerImages = [];
    private RenderTargetFormats? layerFormats;
    internal AttachmentBlend[] OpaqueLayerWrites { get; private set; } = [];
    private readonly Dictionary<int, OpaqueBatch> opaqueMeshes = new();
    private readonly List<OpaqueBatch> opaqueBatches = new();
    private int activeBatches;

    // The stock pool supplies borrowed GL byte offsets. Keep only retained mesh IDs,
    // per-pool origin and the union of the two independently culled range lists.
    internal sealed class OpaqueBatch
    {
        internal int Mesh, Count;
        internal readonly byte[] Origin = new byte[12];
        internal int[] Starts = [], Sizes = [];
        internal uint[] Masks = [];
        private readonly Dictionary<(int Low, int High, int Size), int> ranges = new();

        internal void Reset(int mesh)
        {
            Mesh = mesh;
            Count = 0;
            ranges.Clear();
        }

        internal void Add(int[] offsets, int[] sizes, int count, uint mask)
        {
            if (Count + count > Sizes.Length)
            {
                int capacity = Math.Max(Count + count, Sizes.Length * 2);
                Array.Resize(ref Starts, capacity * 2);
                Array.Resize(ref Sizes, capacity);
                Array.Resize(ref Masks, capacity);
            }
            for (int i = 0; i < count; i++)
            {
                var key = (offsets[2 * i], offsets[2 * i + 1], sizes[i]);
                if (ranges.TryGetValue(key, out int existing)) Masks[existing] |= mask;
                else
                {
                    ranges.Add(key, Count);
                    Starts[Count * 2] = key.Item1;
                    Starts[Count * 2 + 1] = key.Item2;
                    Sizes[Count] = sizes[i];
                    Masks[Count++] = mask;
                }
            }
        }
    }

    internal int OpaqueBatchCount => activeBatches;
    internal OpaqueBatch OpaqueBatchAt(int index) => opaqueBatches[index];
    internal bool SupportsIndirectViewMasks => _context.DrawIndirectFirstInstanceEnabled;

    internal bool BeginRightLiquidDepth(int program, int source, out int target)
    {
        target = 0;
        if (!_programVariants.ContainsKey(program) || _targets.Get(source) is not { } left ||
            _textures.Get(left.DepthTextureId) is not { Format: Format.D32Sfloat } depth) return false;
        if (_targets.Get(rightLiquidTarget) is not { } old || old.Width != left.Width || old.Height != left.Height)
        {
            ReleaseRightLiquidDepth();
            rightLiquidTarget = CreateFramebuffer((int)left.Width, (int)left.Height);
            RightLiquidDepth = _textures.Create(left.Width, left.Height, depth.Format);
            AttachFramebufferTextureLevel(rightLiquidTarget, 0x8D00, RightLiquidDepth, 0);
        }
        _textures.Get(RightLiquidDepth)!.State = depth.State;
        target = rightLiquidTarget;
        return ClearDepthImageToFar(RightLiquidDepth);
    }

    private void ReleaseRightLiquidDepth()
    {
        if (rightLiquidTarget != 0) DeleteFramebuffer(rightLiquidTarget);
        if (RightLiquidDepth != 0) DeleteTexture(RightLiquidDepth);
        rightLiquidTarget = RightLiquidDepth = 0;
    }

    internal void CaptureOpaqueRanges(int program, int mesh, int[] offsets, int[] sizes, int count, int eye)
    {
        if (!opaqueMeshes.TryGetValue(mesh, out var batch))
        {
            if (activeBatches == opaqueBatches.Count) opaqueBatches.Add(new());
            batch = opaqueBatches[activeBatches++];
            batch.Reset(mesh);
            opaqueMeshes.Add(mesh, batch);
            if (!CopyWorldUniform(_programs[program], "origin", "vec3", batch.Origin))
                throw new InvalidOperationException("Missing native terrain origin");
        }
        batch.Add(offsets, sizes, count, 1u << eye);
    }

    internal bool PrepareOpaqueViews(int source, int target, uint slots, out int program, out int framebuffer)
    {
        program = framebuffer = 0;
        var scene = _targets.Get(target);
        if (scene == null || !stereoOpaqueSources.TryGetValue(source, out var definition) ||
            NativeTargetFormats(target, slots) is not { } formats ||
            formats.Samples != SampleCountFlags.Count1Bit || formats.DepthFormat != Format.D32Sfloat ||
            formats.StencilFormat != Format.Undefined || formats.ViewMask != 0 ||
            formats.ColorFormats.Length is < 2 or > 5 ||
            formats.ColorFormats.Any(f => f is not (Format.R8G8B8A8Unorm or Format.R16G16B16A16Sfloat)) ||
            _nativeShaders?.Manifest.FindProgram("chunkopaque-stereo") == null ||
            _nativeShaders.Manifest.FindProgram("opaque-layer") == null) return false;
        if (!stereoOpaquePrograms.TryGetValue(source, out program))
        {
            program = LinkProgram(definition with { PassName = "chunkopaque-stereo" });
            stereoOpaquePrograms[source] = program;
        }
        if (!_programs.TryGetValue(program, out var linked) || !linked.IsNative ||
            NativeVariantOf(program) != NativeVariantOf(source)) return false;
        if (layerProgram == 0)
        {
            ShaderStageDefinition vertex = new() { Type = ShaderStageType.VertexShader, Code = "#version 330\nvoid main(){gl_Position=vec4(0);}" };
            ShaderStageDefinition fragment = new() { Type = ShaderStageType.FragmentShader, Code = "#version 330\nvoid main(){}" };
            if (!CompileShader(vertex) || !CompileShader(fragment)) return false;
            layerProgram = LinkProgram(new ShaderProgramDefinition("opaque-layer", vertex, fragment, null, null));
        }
        if (!_programs.TryGetValue(layerProgram, out var layer) || !layer.IsNative) return false;
        if (_targets.Get(layeredTarget) is not { } old || old.Width != scene.Width || old.Height != scene.Height ||
            !formats.Equals(layerFormats))
        {
            ReleaseOpaqueLayers();
            layeredTarget = CreateFramebuffer((int)scene.Width, (int)scene.Height);
            _targets.Get(layeredTarget)!.ViewMask = 3;
            layerImages = new int[formats.ColorFormats.Length + 1];
            OpaqueLayerWrites = Enumerable.Repeat(AttachmentBlend.Default, formats.ColorFormats.Length).ToArray();
            try
            {
                for (int i = 0; i < layerImages.Length; i++)
                {
                    bool depth = i == formats.ColorFormats.Length;
                    layerImages[i] = _textures.Create(scene.Width, scene.Height,
                        depth ? formats.DepthFormat : formats.ColorFormats[i], layers: 2);
                    AttachFramebufferTextureLevel(layeredTarget, depth ? 0x8D00 : 0x8CE0 + i, layerImages[i], 0);
                }
                layerFormats = formats;
            }
            catch { ReleaseOpaqueLayers(); throw; }
        }
        framebuffer = layeredTarget;
        _targets.Get(framebuffer)!.ClearViews = true;
        opaqueMeshes.Clear();
        activeBatches = 0;
        return true;
    }

    internal void ReleaseOpaqueViews()
    {
        ReleaseRightLiquidDepth();
        ReleaseOpaqueLayers();
    }

    private void ReleaseOpaqueLayers()
    {
        if (layeredTarget != 0) DeleteFramebuffer(layeredTarget);
        foreach (int image in layerImages) if (image != 0) DeleteTexture(image);
        layeredTarget = 0;
        layerImages = [];
        layerFormats = null;
    }

    internal void BindOpaqueViews(NativePipeline pipeline, int source, OpaqueBatch batch,
        float[] view, float[] projection, float[] previousView, float[] previousProjection)
    {
        var stock = _programs[source];
        // The record retains the stock prefix. The extra sampler shifts push members.
        pipeline.Program.SetUniform(0, stock.UniformShadow);
        Span<byte> leftView = stackalloc byte[64];
        if (!CopyWorldUniform(stock, "modelViewMatrix", "mat4", leftView))
            throw new InvalidOperationException("Missing native terrain view");
        WriteNative(pipeline, pipeline.Uniform("modelViewMatrix"), leftView);
        WriteNative(pipeline, pipeline.Uniform("origin"), batch.Origin);
        WriteNative(pipeline, pipeline.Uniform("rightView"), view);
        WriteNative(pipeline, pipeline.Uniform("rightProjection"), projection);
        WriteNative(pipeline, pipeline.Uniform("rightPrevView"), previousView);
        WriteNative(pipeline, pipeline.Uniform("rightPrevProjection"), previousProjection);
    }

    // Insert only covered samples at the original pool boundary, depth testing
    // against that eye's earlier passes. The ordinary later passes see their
    // original scene attachments, including motion, G-buffer and depth.
    internal void CompositeOpaqueLayer(NativePassDescription pass, int eye, AttachmentBlend[] blend)
    {
        var formats = NativeTargetFormats(pass.FramebufferId, pass.ColorSlots);
        if (!layerFormats!.Equals(formats)) throw new InvalidOperationException("Stereo opaque target changed mid-pair");
        var pipeline = RequestNativePipeline(new NativePipelineDescription
        {
            ProgramId = layerProgram, Targets = formats, Blend = blend,
            DepthTest = true, DepthWrite = true
        }, out string error) ?? throw new InvalidOperationException(error);
        Span<NativeTexture> bindings = stackalloc NativeTexture[6];
        for (int i = 0; i < 5; i++)
            bindings[i] = new(pipeline.Sampler("color" + i), layerImages[i < layerImages.Length - 1 ? i : 0]);
        bindings[5] = new(pipeline.Sampler("eyeDepth"), layerImages[^1]);
        if (!BeginNativePass(pass, layerImages)) throw new InvalidOperationException(NativeDrawRefusal);
        try
        {
            WriteNative(pipeline, pipeline.Uniform("eyeLayer"), eye);
            if (!DrawNativeFullscreen(pipeline, bindings, requirePipeline: true))
                throw new InvalidOperationException(NativeDrawRefusal);
        }
        finally { EndNativePass(); }
    }
}
