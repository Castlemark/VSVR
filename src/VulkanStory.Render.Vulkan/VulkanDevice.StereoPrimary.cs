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
            if (texture.SamplingLayer == layer) continue;
            texture.SamplingLayer = layer;
            for (int i = 0; i < _frameTextureValues.Length; i++)
                if (_frameTextureValues[i].Resource == texture.Id)
                    _frameTextureValues[i] = _frameTextureValues[i] with { View = texture.ViewOfLayer(layer) };
        }
        if (_targets.Get(transparent)?.DepthTextureId == scene.DepthTextureId)
            _targets.Attach(transparent, -1, scene.DepthTextureId, layer);
    }

    internal bool CanPairPrimary(int target) => target == primarySource && primaryBoth != 0 &&
        _targets.Get(target) is { DepthLayer: 0 } scene && scene.DepthTextureId == _targets.Get(primaryBoth)?.DepthTextureId;

    internal bool DrawRightBackground(NativePassDescription pass, NativePipeline pipeline, int mesh,
        ReadOnlySpan<NativeTexture> textures, ReadOnlySpan<int> reads, WorldEyeInputs right, bool sky, bool follow)
    {
        string view = sky ? "modelViewMatrix" : "viewMatrix";
        Span<byte> previous = stackalloc byte[128];
        if (!CanPairPrimary(pass.FramebufferId) ||
            !CopyWorldUniform(pipeline.Program, view, "mat4", previous[..64]) ||
            !CopyWorldUniform(pipeline.Program, "projectionMatrix", "mat4", previous[64..])) return false;
        Span<float> rotation = stackalloc float[16];
        right.View.CopyTo(rotation);
        if (follow) rotation[12] = rotation[13] = rotation[14] = 0;
        int source = pass.FramebufferId;
        int rateEye = _xrRateEye;
        try
        {
            SetXrFoveationEye(1);
            pass.FramebufferId = primaryRight;
            if (!BeginNativePass(pass, reads)) return false;
            WriteNative(pipeline, pipeline.Uniform(view), rotation);
            WriteNative(pipeline, pipeline.Uniform("projectionMatrix"), right.Projection);
            return DrawNativeMesh(pipeline, mesh, textures, requirePipeline: true);
        }
        finally
        {
            EndNativePass();
            SetXrFoveationEye(rateEye);
            pass.FramebufferId = source;
            WriteNative(pipeline, pipeline.Uniform(view), previous[..64]);
            WriteNative(pipeline, pipeline.Uniform("projectionMatrix"), previous[64..]);
        }
    }
}
