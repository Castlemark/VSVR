using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private int primarySource, primaryRight, primaryBoth;
    internal int StereoPrimaryTarget => primaryBoth;
    internal long PrimaryPasses { get; private set; }
    internal bool ClearBothPrimaryLayers { get; set; }

    internal bool CaptureRightTerrain(int id, OcclusionCamera camera)
    {
        if (_textures.Get(id) is not { StereoPrimary: true, SamplingLayer: 0 } depth) return false;
        depth.SamplingLayer = 1;
        try { return StereoOcclusion(1).Capture(id, camera); }
        finally { depth.SamplingLayer = 0; }
    }

    internal int CreatePrimaryAttachment(int width, int height, TextureInternalFormat format, bool stereo)
    {
        int id = _textures.Create((uint)width, (uint)height, GlEnums.TextureFormatFrom(format), layers: stereo ? 2u : 1u);
        RecordGlInternalFormat(id, (int)format);
        if (stereo)
        {
            var texture = _textures.Get(id)!;
            texture.StereoPrimary = true;
            texture.SamplingLayer = 0;
        }
        return id;
    }

    internal void ReleasePrimaryViews()
    {
        if (primaryBoth != 0) DeleteFramebuffer(primaryBoth);
        if (primaryRight != 0) DeleteFramebuffer(primaryRight);
        primaryBoth = primaryRight = primarySource = 0;
    }

    internal void SelectPrimaryEye(int source, int transparent, int eye)
    {
        var scene = _targets.Get(source);
        if (scene == null || _textures.Get(scene.DepthTextureId) is not { StereoPrimary: true } depth) return;
        if (primarySource != source)
        {
            ReleasePrimaryViews();
            primaryRight = CreateFramebuffer((int)scene.Width, (int)scene.Height);
            primaryBoth = CreateFramebuffer((int)scene.Width, (int)scene.Height);
            _targets.Get(primaryBoth)!.ViewMask = 3;
            MarkXrEyeSpaceTarget(primaryBoth, "Multiview");
            MarkXrEyeSpaceTarget(primaryRight, "Primary");
            primarySource = source;
        }
        uint layer = (uint)eye;
        for (int slot = -1; slot < scene.Color.Length; slot++)
        {
            int id = slot < 0 ? scene.DepthTextureId : scene.Color[slot].TextureId;
            if (id == 0) continue;
            var texture = _textures.Get(id)!;
            if (!texture.StereoPrimary) throw new InvalidOperationException("Mixed stereo primary attachments");
            _targets.Attach(primaryBoth, slot, id);
            _targets.Attach(primaryRight, slot, id, 1);
            _targets.Attach(source, slot, id, layer);
            SelectSamplingLayer(texture, layer);
        }
        if (_targets.Get(transparent)?.DepthTextureId == scene.DepthTextureId)
            _targets.Attach(transparent, -1, scene.DepthTextureId, layer);
    }

    internal bool CanPairPrimary(int target) => target == primarySource && primaryBoth != 0 &&
        _targets.Get(target) is { DepthLayer: 0 } scene && scene.DepthTextureId == _targets.Get(primaryBoth)?.DepthTextureId;

    private NativeTexture BindStereoLiquid(NativePipeline stock, NativePipeline stereo)
    {
        var slot = stereo.Sampler("rightLiquidDepth");
        // The additional sampler precedes the stock scalar push fields.
        // BeginNativeDraw fills all sampler slots from the texture list.
        if (stock.Program.PushShadow is { } push && push.Length > slot.PushOffset)
            push.AsSpan(slot.PushOffset).CopyTo(stereo.Program.PushShadow.AsSpan(slot.PushOffset + Shaders.ProgramInterfaceLayout.SlotBytes));
        return new(slot, StereoLiquidDepth, RightEye: true);
    }

    internal bool DrawStereoBackground(NativePassDescription pass, NativePipeline stock, int mesh,
        ReadOnlySpan<NativeTexture> textures, ReadOnlySpan<int> reads, WorldEyeInputs right, bool follow)
    {
        if (!CanPairPrimary(pass.FramebufferId) ||
            !PrepareOpaqueViews(stock.ProgramId, pass.FramebufferId, pass.ColorSlots, out int stereo)) return false;
        var request = stock.Description.CopyForRetention();
        request.ProgramId = stereo;
        request.PassName = _programNames[stereo];
        request.Targets = NativeTargetFormats(primaryBoth, pass.ColorSlots)!;
        var pipeline = RequestNativePipeline(request, out _, reuseDescription: true);
        if (pipeline == null) return false;
        pipeline.Program.SetUniform(0, stock.Program.UniformShadow);
        if (_programNames[stock.ProgramId] == "standard") BindRightWorld(pipeline, right);
        else
        {
            Span<float> rotation = stackalloc float[16];
            right.View.CopyTo(rotation);
            if (follow) rotation[12] = rotation[13] = rotation[14] = 0;
            WriteNative(pipeline, pipeline.Uniform("rightView"), rotation);
            WriteNative(pipeline, pipeline.Uniform("rightProjection"), right.Projection);
        }
        Span<NativeTexture> samples = stackalloc NativeTexture[textures.Length + 1];
        Span<int> inputs = stackalloc int[reads.Length + 1];
        textures.CopyTo(samples);
        reads.CopyTo(inputs);
        samples[^1] = BindStereoLiquid(stock, pipeline);
        inputs[^1] = StereoLiquidDepth;
        int source = pass.FramebufferId;
        try
        {
            pass.FramebufferId = primaryBoth;
            if (!BeginNativePass(pass, reads.Contains(StereoLiquidDepth) ? reads : inputs)) return false;
            return DrawNativeMesh(pipeline, mesh, samples, requirePipeline: true);
        }
        finally
        {
            EndNativePass();
            pass.FramebufferId = source;
        }
    }
}
