using Silk.NET.Vulkan;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private readonly Dictionary<int, ShaderProgramDefinition> stereoOpaqueSources = new();
    private readonly Dictionary<int, int> stereoOpaquePrograms = new();
    private int layerProgram, stereoMeshProgram;
    private sealed class TerrainLayer
    {
        internal int Target;
        internal int[] Images = [];
        internal RenderTargetFormats? Formats;
    }
    private readonly List<TerrainLayer> terrainLayers = new();
    private int liquidViews, liquidSource;
    private ulong liquidClear, rightLiquidClear;
    internal int StereoLiquidDepth { get; private set; }
    internal AttachmentBlend[] OpaqueLayerWrites { get; private set; } = [];
    private readonly Dictionary<int, OpaqueBatch> opaqueMeshes = new();
    private readonly List<OpaqueBatch> opaqueBatches = new();
    private int activeBatches, rightBatchCursor;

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
            // A right batch is visited at most once. Most pools have identical
            // visibility; emit their masks without hashing or moving spans.
            if (mask == 2 && Count == count &&
                Sizes.AsSpan(0, count).SequenceEqual(sizes.AsSpan(0, count)) &&
                Starts.AsSpan(0, count * 2).SequenceEqual(offsets.AsSpan(0, count * 2)))
            {
                Masks.AsSpan(0, count).Fill(3);
                return;
            }
            if (Count + count > Sizes.Length)
            {
                int capacity = Math.Max(Count + count, Sizes.Length * 2);
                Array.Resize(ref Starts, capacity * 2);
                Array.Resize(ref Sizes, capacity);
                Array.Resize(ref Masks, capacity);
            }
            if (mask == 1 || Count == 0)
            {
                offsets.AsSpan(0, count * 2).CopyTo(Starts.AsSpan(Count * 2));
                sizes.AsSpan(0, count).CopyTo(Sizes.AsSpan(Count));
                Masks.AsSpan(Count, count).Fill(mask);
                Count += count;
                return;
            }
            int leftCount = Count;
            for (int i = 0; i < leftCount; i++)
                ranges.TryAdd((Starts[2 * i], Starts[2 * i + 1], Sizes[i]), i);
            Move(0, count, leftCount);
            Count = 0;
            int left = 0;
            for (int i = 0; i < count; i++)
            {
                var key = (offsets[2 * i], offsets[2 * i + 1], sizes[i]);
                // Preserve both subsequences. Only fold a right range into a
                // left range if that cannot move it ahead of an earlier draw.
                if (ranges.TryGetValue(key, out int existing) && existing >= left)
                {
                    int length = existing - left + 1;
                    Move(count + left, Count, length);
                    Count += length;
                    Masks[Count - 1] = 3;
                    left = existing + 1;
                }
                else
                {
                    Starts[Count * 2] = key.Item1;
                    Starts[Count * 2 + 1] = key.Item2;
                    Sizes[Count] = sizes[i];
                    Masks[Count++] = 2;
                }
            }
            Move(count + left, Count, leftCount - left);
            Count += leftCount - left;
        }

        private void Move(int from, int to, int length)
        {
            if (length == 0 || from == to) return;
            Array.Copy(Starts, from * 2, Starts, to * 2, length * 2);
            Array.Copy(Sizes, from, Sizes, to, length);
            Array.Copy(Masks, from, Masks, to, length);
        }
    }

    internal int OpaqueBatchCount => activeBatches;
    internal OpaqueBatch OpaqueBatchAt(int index) => opaqueBatches[index];
    internal bool SupportsIndirectViewMasks => _context.DrawIndirectFirstInstanceEnabled;

    internal int CreateStereoLiquidDepth(int width, int height)
    {
        int id = _textures.Create((uint)width, (uint)height, Format.D32Sfloat, layers: 2);
        RecordGlInternalFormat(id, (int)TextureInternalFormat.DepthComponent32);
        _textures.Get(id)!.SamplingLayer = 0;
        return id;
    }

    internal void ResetLiquidPair()
    {
        if (liquidSource != 0 && _targets.Get(liquidSource)?.DepthTextureId == StereoLiquidDepth &&
            _textures.Get(StereoLiquidDepth) is { SamplingLayer: 1 } depth)
            SelectLiquidLayer(depth, 0);
        liquidClear = rightLiquidClear = 0;
        liquidSource = StereoLiquidDepth = 0;
    }

    internal bool BeginLiquidPool(int source, out int target)
    {
        target = 0;
        if (_targets.Get(source) is not { DepthLayer: 0, DepthMipLevel: 0 } scene ||
            _textures.Get(scene.DepthTextureId) is not { SamplingLayer: 0, Format: Format.D32Sfloat } depth ||
            depth.Id != liquidClear || (liquidSource != 0 && liquidSource != source)) return false;
        if (_targets.Get(liquidViews) is not { } old || old.DepthTextureId != scene.DepthTextureId ||
            old.Width != scene.Width || old.Height != scene.Height)
        {
            ReleaseLiquidViews();
            liquidViews = CreateFramebuffer((int)scene.Width, (int)scene.Height);
            _targets.Get(liquidViews)!.ViewMask = 3;
            if (scene.XrEyeSpace != null) MarkXrEyeSpaceTarget(liquidViews, "Multiview");
            _targets.Attach(liquidViews, -1, scene.DepthTextureId);
        }
        liquidSource = source;
        StereoLiquidDepth = scene.DepthTextureId;
        target = liquidViews;
        return true;
    }

    internal bool LiquidDepthReady => liquidClear != 0 && _textures.Get(StereoLiquidDepth)?.Id == liquidClear;

    internal bool UseRightLiquidLayer(int source)
    {
        if (source != liquidSource || _targets.Get(source)?.DepthTextureId != StereoLiquidDepth ||
            _textures.Get(StereoLiquidDepth) is not { } depth || depth.Id != rightLiquidClear ||
            depth.Id != liquidClear) return false;
        if (depth.SamplingLayer != 1) SelectLiquidLayer(depth, 1);
        return true;
    }

    private void SelectLiquidLayer(VulkanTexture depth, uint layer)
    {
        _targets.Attach(liquidSource, -1, StereoLiquidDepth, layer);
        depth.SamplingLayer = layer;
        // Unnamed frame samplers retain the previous draw's descriptor.
        for (int i = 0; i < _frameTextureValues.Length; i++)
            if (_frameTextureValues[i].Resource == depth.Id)
                _frameTextureValues[i] = _frameTextureValues[i] with { View = depth.ViewOfLayer(layer) };
    }

    private void ReleaseLiquidViews()
    {
        if (liquidViews != 0) DeleteFramebuffer(liquidViews);
        liquidViews = 0; // The stock framebuffer owns the image.
    }

    internal void CaptureOpaqueRanges(int program, int mesh, int[] offsets, int[] sizes, int count, int eye)
    {
        // A mesh visited out of order cannot be folded back into an earlier
        // draw. Retain that occurrence with only the current eye's mask.
        opaqueMeshes.TryGetValue(mesh, out var batch);
        int expected = eye == 1 ? rightBatchCursor : activeBatches - 1;
        int location = batch == null ? -1 :
            expected >= 0 && expected < activeBatches && opaqueBatches[expected] == batch
                ? expected : opaqueBatches.IndexOf(batch, 0, activeBatches);
        if (batch == null || (eye == 1 ? location < rightBatchCursor : location != activeBatches - 1))
        {
            if (activeBatches == opaqueBatches.Count) opaqueBatches.Add(new());
            batch = opaqueBatches[activeBatches];
            location = eye == 1 ? rightBatchCursor : activeBatches;
            if (eye == 1 && rightBatchCursor < activeBatches)
            {
                opaqueBatches.RemoveAt(activeBatches);
                opaqueBatches.Insert(rightBatchCursor, batch);
            }
            activeBatches++;
            batch.Reset(mesh);
            opaqueMeshes[mesh] = batch;
            if (!CopyWorldUniform(_programs[program], "origin", "vec3", batch.Origin))
                throw new InvalidOperationException("Missing native terrain origin");
        }
        if (eye == 1) rightBatchCursor = location + 1;
        batch.Add(offsets, sizes, count, 1u << eye);
    }

    internal bool PrepareOpaqueViews(int source, int target, uint slots, out int program)
    {
        program = 0;
        var scene = _targets.Get(target);
        if (scene == null || !stereoOpaqueSources.TryGetValue(source, out var definition) ||
            NativeTargetFormats(target, slots) is not { } formats ||
            formats.Samples != SampleCountFlags.Count1Bit || formats.DepthFormat != Format.D32Sfloat ||
            formats.StencilFormat != Format.Undefined || formats.ViewMask != 0 ||
            formats.ColorFormats.Length > 5 ||
            formats.ColorFormats.Any(f => f is not (Format.Undefined or Format.R8G8B8A8Unorm or Format.R16G16B16A16Sfloat))) return false;
        if (!stereoOpaquePrograms.TryGetValue(source, out program))
        {
            if (_nativeShaders?.Manifest.FindProgram(definition.PassName + "-stereo") == null) return false;
            program = LinkProgram(definition with { PassName = definition.PassName + "-stereo" });
            stereoOpaquePrograms[source] = program;
        }
        if (!_programs.TryGetValue(program, out var linked) || !linked.IsNative ||
            NativeVariantOf(program) != NativeVariantOf(source)) return false;
        return EnsureLayerProgram("opaque-layer", ref layerProgram);
    }

    internal void BeginTerrainCapture()
    {
        opaqueMeshes.Clear();
        activeBatches = rightBatchCursor = 0;
    }

    private bool EnsureLayerProgram(string name, ref int id)
    {
        if (id == 0)
        {
            if (_nativeShaders?.Manifest.FindProgram(name) == null) return false;
            ShaderStageDefinition vertex = new() { Type = ShaderStageType.VertexShader, Code = "#version 330\nvoid main(){gl_Position=vec4(0);}" };
            ShaderStageDefinition fragment = new() { Type = ShaderStageType.FragmentShader, Code = "#version 330\nvoid main(){}" };
            if (!CompileShader(vertex) || !CompileShader(fragment)) return false;
            id = LinkProgram(new ShaderProgramDefinition(name, vertex, fragment, null, null));
        }
        return _programs.TryGetValue(id, out var linked) && linked.IsNative;
    }

    internal string? DrawStereoSolid(int mesh, int target, int layer, string name, bool append,
        float[] left, float[] right, System.Numerics.Vector3 offset, System.Numerics.Vector3 color)
    {
        int layout = NativeMeshLayoutId(mesh);
        if (layout < 0) return "missing mesh layout";
        if (_targets.Get(target) is not { } scene || NativeTargetFormats(target, 1) is not { } formats ||
            formats.Samples != SampleCountFlags.Count1Bit || formats.DepthFormat != Format.D32Sfloat ||
            formats.StencilFormat != Format.Undefined || formats.ViewMask != 0 ||
            formats.ColorFormats.Length != 1 ||
            formats.ColorFormats[0] is not (Format.R8G8B8A8Unorm or Format.R16G16B16A16Sfloat))
            return "incompatible color or depth target";
        if (!EnsureLayerProgram("opaque-layer", ref layerProgram) ||
            !EnsureLayerProgram("solid-stereo", ref stereoMeshProgram)) return "native solid or resolve shader unavailable";

        int framebuffer;
        if (append)
        {
            var retained = terrainLayers[layer];
            if (!formats.Equals(retained.Formats) || _targets.Get(retained.Target) is not { } prior ||
                prior.Width != scene.Width || prior.Height != scene.Height) return "opaque target changed";
            framebuffer = retained.Target;
        }
        else
        {
            if (!TryAcquireTerrainLayer(layer, target, 1, out framebuffer)) return "stereo slot allocation failed";
        }
        var pipeline = RequestNativePipeline(new NativePipelineDescription
        {
            ProgramId = stereoMeshProgram, VertexLayoutId = layout,
            Targets = NativeTargetFormats(framebuffer, 1)!,
            DepthTest = true, DepthWrite = true, Blend = OpaqueLayerWrites
        }, out string error);
        if (pipeline == null) return error;
        WriteNative(pipeline, pipeline.Uniform("leftClip"), left);
        WriteNative(pipeline, pipeline.Uniform("rightClip"), right);
        WriteNative(pipeline, pipeline.Uniform("meshOffset"), offset.X, offset.Y, offset.Z);
        WriteNative(pipeline, pipeline.Uniform("meshColor"), color.X, color.Y, color.Z);
        try
        {
            var pass = new NativePassDescription { Name = name, FramebufferId = framebuffer, ColorSlots = 1, Flags = PassFlags.AllowSplit };
            if (!BeginNativePass(pass) || !DrawNativeMesh(pipeline, mesh, [], requirePipeline: true))
                throw new InvalidOperationException("Multiview solid: " + NativeDrawRefusal);
        }
        finally { EndNativePass(); }
        return null;
    }

    // TextureManager adds dimensions and format to allocation exceptions.
    private static bool StereoAllocationFailed(InvalidOperationException error) =>
        error.GetBaseException() is VulkanMemoryAllocationException
        { Result: Result.ErrorOutOfDeviceMemory or Result.ErrorOutOfHostMemory };

    // Allocate only for nonempty captures. Keep each result until the matching
    // right-eye call, including repeated draws of the same pool in different passes.
    internal bool TryAcquireTerrainLayer(int index, int target, uint slots, out int framebuffer)
    {
        if (index == terrainLayers.Count) terrainLayers.Add(new());
        try
        {
            framebuffer = AcquireStereoTarget(terrainLayers[index], target, slots);
            return true;
        }
        catch (InvalidOperationException error) when (StereoAllocationFailed(error))
        {
            framebuffer = 0;
            return false;
        }
    }

    private int AcquireStereoTarget(TerrainLayer layer, int target, uint slots)
    {
        var scene = _targets.Get(target)!;
        var formats = NativeTargetFormats(target, slots)!;
        if (_targets.Get(layer.Target) is not { } old || old.Width != scene.Width || old.Height != scene.Height ||
            !formats.Equals(layer.Formats))
        {
            ReleaseTerrainLayer(layer);
            layer.Target = CreateFramebuffer((int)scene.Width, (int)scene.Height);
            _targets.Get(layer.Target)!.ViewMask = 3;
            if (scene.XrEyeSpace != null) MarkXrEyeSpaceTarget(layer.Target, "Multiview");
            layer.Images = new int[formats.ColorFormats.Count(f => f != Format.Undefined) + 1];
            try
            {
                int image = 0;
                for (int i = 0; i <= formats.ColorFormats.Length; i++)
                {
                    bool depth = i == formats.ColorFormats.Length;
                    if (!depth && formats.ColorFormats[i] == Format.Undefined) continue;
                    layer.Images[image] = _textures.Create(scene.Width, scene.Height,
                        depth ? formats.DepthFormat : formats.ColorFormats[i], layers: 2);
                    AttachFramebufferTextureLevel(layer.Target, depth ? 0x8D00 : 0x8CE0 + i, layer.Images[image++], 0);
                }
                layer.Formats = formats;
            }
            catch { ReleaseTerrainLayer(layer); throw; }
        }
        if (OpaqueLayerWrites.Length != formats.ColorFormats.Length)
            OpaqueLayerWrites = Enumerable.Repeat(AttachmentBlend.Default, formats.ColorFormats.Length).ToArray();
        _targets.Get(layer.Target)!.ClearViews = true;
        return layer.Target;
    }

    internal void ReleaseOpaqueViews()
    {
        ReleaseTerrainLayer(entityTarget);
        ReleaseLiquidViews();
        TrimTerrainLayers(0);
    }

    internal void TrimTerrainLayers(int count)
    {
        while (terrainLayers.Count > count)
        {
            ReleaseTerrainLayer(terrainLayers[^1]);
            terrainLayers.RemoveAt(terrainLayers.Count - 1);
        }
    }

    private void ReleaseTerrainLayer(TerrainLayer layer)
    {
        if (layer.Target != 0) DeleteFramebuffer(layer.Target);
        foreach (int image in layer.Images) if (image != 0) DeleteTexture(image);
        layer.Target = 0;
        layer.Images = [];
        layer.Formats = null;
    }

    internal readonly record struct WorldEyeInputs(float[] View, float[] Projection,
        float[] PreviousView, float[] PreviousProjection, System.Numerics.Vector2 Jitter);

    internal void BindOpaqueViews(NativePipeline pipeline, int source, OpaqueBatch batch, WorldEyeInputs right)
    {
        var stock = _programs[source];
        // The record retains the stock prefix. The extra sampler shifts push members.
        pipeline.Program.SetUniform(0, stock.UniformShadow);
        Span<byte> leftView = stackalloc byte[64];
        if (!CopyWorldUniform(stock, "modelViewMatrix", "mat4", leftView))
            throw new InvalidOperationException("Missing native terrain view");
        WriteNative(pipeline, pipeline.Uniform("modelViewMatrix"), leftView);
        WriteNative(pipeline, pipeline.Uniform("origin"), batch.Origin);
        BindRightWorld(pipeline, right);
    }

    private void BindRightWorld(NativePipeline pipeline, WorldEyeInputs right)
    {
        WriteNative(pipeline, pipeline.Uniform("rightView"), right.View);
        WriteNative(pipeline, pipeline.Uniform("rightProjection"), right.Projection);
        WriteNative(pipeline, pipeline.Uniform("rightPrevView"), right.PreviousView);
        WriteNative(pipeline, pipeline.Uniform("rightPrevProjection"), right.PreviousProjection);
        WriteNative(pipeline, pipeline.Uniform("rightJitterPx"), right.Jitter.X, right.Jitter.Y);
    }

    // Insert only covered samples at the original pool boundary, depth testing
    // against that eye's earlier passes. The ordinary later passes see their
    // original scene attachments, including motion, G-buffer and depth.
    internal bool TryCompositeOpaqueLayer(int index, NativePassDescription pass, int eye, AttachmentBlend[] blend)
        => TryCompositeLayer(terrainLayers[index], pass, eye, blend);

    private readonly NativePipelineDescription resolveRequest = new() { DepthTest = true, DepthWrite = true };
    private static readonly string[] LayerSamplers = ["color0", "color1", "color2", "color3", "color4"];

    private bool TryCompositeLayer(TerrainLayer layer, NativePassDescription pass, int eye, AttachmentBlend[] blend)
    {
        var layerImages = layer.Images;
        var formats = NativeTargetFormats(pass.FramebufferId, pass.ColorSlots);
        // Decline before recording any writes so the caller can draw this eye normally.
        if (formats == null || !formats.Equals(layer.Formats) ||
            _targets.Get(layer.Target) is not { } source ||
            _targets.Get(ResolveNativeFramebuffer(pass.FramebufferId)) is not { } destination ||
            source.Width != destination.Width || source.Height != destination.Height) return false;
        resolveRequest.ProgramId = layerProgram;
        resolveRequest.Targets = formats;
        resolveRequest.Blend = blend;
        var pipeline = RequestNativePipeline(resolveRequest, out string error, reuseDescription: true)
            ?? throw new InvalidOperationException(error);
        Span<NativeTexture> bindings = stackalloc NativeTexture[6];
        int image = 0;
        for (int i = 0; i < 5; i++)
            bindings[i] = new(pipeline.Sampler(LayerSamplers[i]), layerImages[
                i < formats.ColorFormats.Length && formats.ColorFormats[i] != Format.Undefined ? image++ : 0]);
        bindings[5] = new(pipeline.Sampler("eyeDepth"), layerImages[^1]);
        // One texel per pixel: coarse shading here would broadcast a neighbour's
        // coverage, depth and motion across the edge of a primitive.
        _targets.EndRendering(Commands);
        using var timing = Vr.XrRuntime.ProfileTimedRun ? BeginGpuSection("xr_mv_resolve") : default;
        _resolvingEyeLayer = true;
        try
        {
            if (!BeginNativePass(pass, layerImages)) throw new InvalidOperationException(NativeDrawRefusal);
            WriteNative(pipeline, pipeline.Uniform("eyeLayer"), eye);
            if (!DrawNativeFullscreen(pipeline, bindings, requirePipeline: true))
                throw new InvalidOperationException(NativeDrawRefusal);
            return true;
        }
        finally
        {
            _resolvingEyeLayer = false;
            EndNativePass();
        }
    }
}
