using VulkanStory.Render.Vulkan;
using Silk.NET.Vulkan;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

// Retained NativePostFinal composition: only scene color is written; glow is
// sampled outside the attachment scope. Baseline 386e0d05386d0b228b439d09aeca851428f7bbf3.
internal sealed partial class GameGraphicsAdapter
{
    private readonly NativeFullscreenPass nativeFinal = new("final",
        ["ambientBloomLevel", "optimumSsaoInScene", "optimumAoDebug", "invFrameSizeIn", "gammaLevel", "extraGamma",
            "contrastLevel", "brightnessLevel", "sepiaLevel", "windWaveCounter", "glitchEffectStrength",
            "sunPosScreenIn", "sunPos3dIn", "playerViewVector", "damageVignetting", "damageVignettingSide", "frostVignetting",
            "godRaysInScene", "optimumSkipFxaa"],
        ["primaryScene", "glowParts", "bloomParts", "godrayParts", "ssaoScene"]);
    private readonly NativePassDescription nativeFinalPassRequest = new() { Name = "FinalComposition/0" };
    private readonly NativePipelineDescription nativeFinalPipelineRequest = new();
    private static readonly AttachmentBlend[] FinalUpscaledBlend = NativeFinalBlend(1u);
    private static readonly AttachmentBlend[] FinalSceneBlend = NativeFinalBlend(~(1u << 1));
    /// <summary>Composes scene post outputs into the presentation target and records whether the upscaled composite is ready.</summary>
    internal bool RenderFinalComposition()
    {
        var renderer = RequireDevice();
        if (!GameFramebufferBindings.OffscreenEnabled(platform!)) return false;
        var buffers = platform!.FrameBuffers;
        var primary = NativePostTarget(buffers, PrimaryIndex) ?? throw new InvalidOperationException("Final primary target is missing.");
        var composite = UpscaledThisFrame ? NativePostTarget(buffers, UpscaledSceneIndex) ?? primary : primary;
        int scene = UseResolvedScene ? taaResolvedColor :
            NativePostTarget(buffers, LumaIndex)?.ColorTextureIds[0] ?? throw new InvalidOperationException("Final luma target is missing.");
        var bloom = NativePostTarget(buffers, BlurVerticalLowResIndex) ?? throw new InvalidOperationException("Final bloom target is missing.");
        var rays = NativePostTarget(buffers, GodRaysIndex) ?? throw new InvalidOperationException("Final god-ray target is missing.");
        ShaderProgramFinal final = ShaderPrograms.Final;
        if (!NativeProgramUsable(final)) throw new InvalidOperationException("Final shader is not loaded.");
        bool ssao = GameFrameBindings.RenderSsao(platform);
        bool debug = AoSettings.Settings.AmbientOcclusionDebugView && ssao;
        int ao = ssao ? debug && AmbientOcclusionTexture != 0 ? AmbientOcclusionTexture :
            NativePostTarget(buffers, NativeSsaoBlurVerticalIndex)?.ColorTextureIds[0] ?? 0 : 0;
        ReadOnlySpan<int> inputs = stackalloc int[]
            { scene, PostGlowTexture(), bloom.ColorTextureIds[0], rays.ColorTextureIds[0], ao };
        uint slots = UpscaledThisFrame ? 1u : ~(1u << 1);
        ReadOnlySpan<int> reads = ao > 0 && !inputs[..4].Contains(ao) ? inputs : inputs[..4];
        SetFramebuffer(composite, keepViewport: !UpscaledThisFrame);
        Stated.SetDrawBuffers(composite.FboId, 1u); Stated.DepthTest = false;
        ToggleBlend(true, Vintagestory.API.Client.EnumBlendMode.Standard);
        NativePipeline? pipeline = NativePostPipeline(nativeFinal, final.ProgramId, composite.FboId, slots,
            slots == 1u ? FinalUpscaledBlend : FinalSceneBlend, false, false, CompareOp.Less, nativeFinalPipelineRequest);
        nativeFinalPassRequest.FramebufferId = composite.FboId;
        nativeFinalPassRequest.ColorSlots = slots;
        bool drawn = false;
        try
        {
            if (pipeline == null)
            {
                StatedProgram = final.ProgramId;
                BindOwnedInputs(final.ProgramId, nativeFinal.SamplerNames, inputs);
                WriteFinalUniforms(null, final.ProgramId, composite.Width, composite.Height, ssao, debug);
                drawn = DrawOwnedFullscreen("FinalComposition/0", slots, requirePipeline: true);
                StatedProgram = 0;
            }
            else if (renderer.BeginNativePass(nativeFinalPassRequest, reads))
            {
                WriteFinalUniforms(pipeline, final.ProgramId, composite.Width, composite.Height, ssao, debug);
                Span<NativeTexture> textures = stackalloc NativeTexture[inputs.Length];
                for (int index = 0; index < inputs.Length; index++) textures[index] = new NativeTexture(nativeFinal.Samplers[index], inputs[index]);
                drawn = renderer.DrawNativeFullscreen(pipeline, textures, requirePipeline: true);
            }
        }
        finally
        {
            renderer.EndNativePass();
            if (pipeline == null) StatedProgram = 0;
            Stated.SetDrawBuffers(composite.FboId, ssao ? 15u : 3u);
        }
        UpscaledCompositeReady = UpscaledThisFrame && drawn;
        if (!drawn) throw new InvalidOperationException("Required final composition did not draw: " +
            (pipeline == null ? lastStatedDrawRefusal : renderer.NativeDrawRefusal));
        return true;
    }
    private static AttachmentBlend[] NativeFinalBlend(uint slots)
    {
        AttachmentBlend[] blend = NativeOpaqueBlend(slots);
        if (blend.Length > 0) blend[0].Enabled = true;
        for (int index = 1; index < blend.Length; index++) blend[index].WriteMask = 0;
        return blend;
    }
    private void WriteFinalUniforms(NativePipeline? pipeline, int program, int width, int height, bool ssao, bool debug)
    {
        var renderer = RequireDevice();
        void Scalar(int index, float value)
        {
            if (pipeline != null) renderer.WriteNative(pipeline, nativeFinal.Uniforms[index], value);
            else renderer.SetUniform(program, OwnedUniform(program, nativeFinal.UniformNames[index]), value);
        }
        void Integer(int index, int value)
        {
            if (pipeline != null) renderer.WriteNative(pipeline, nativeFinal.Uniforms[index], value);
            else renderer.SetUniform(program, OwnedUniform(program, nativeFinal.UniformNames[index]), value);
        }
        void Vector(int index, Vec3f value)
        {
            if (pipeline != null) WriteNativeVec3(pipeline, nativeFinal.Uniforms[index], value);
            else renderer.SetUniform(program, OwnedUniform(program, nativeFinal.UniformNames[index]), value.X, value.Y, value.Z);
        }
        Scalar(0, NativeAmbientBloomLevel());
        Integer(1, AmbientOcclusionInScene || !ssao ? 1 : 0);
        Integer(2, debug ? AmbientOcclusionInScene ? 2 : 1 : 0);
        if (pipeline != null) renderer.WriteNative(pipeline, nativeFinal.Uniforms[3], 1f / width, 1f / height);
        else renderer.SetUniform(program, OwnedUniform(program, "invFrameSizeIn"), 1f / width, 1f / height);
        Scalar(4, ClientSettings.GammaLevel); Scalar(5, ClientSettings.ExtraGammaLevel);
        Scalar(6, PostUniforms.ExtraContrastLevel);
        Scalar(7, ClientSettings.BrightnessLevel + Math.Max(0f, PostUniforms.DropShadowIntensity * 2f - 1.66f) / 3f);
        Scalar(8, PostUniforms.SepiaLevel + PostUniforms.ExtraSepia);
        Scalar(9, PostUniforms.WindWaveCounter); Scalar(10, PostUniforms.GlitchStrength);
        if (GameFrameBindings.RenderGodRays(platform!))
        { Vector(11, PostUniforms.SunPositionScreen); Vector(12, PostUniforms.SunPosition3D); Vector(13, PostUniforms.PlayerViewVector); }
        Scalar(14, PostUniforms.DamageVignetting); Scalar(15, PostUniforms.DamageVignettingSide); Scalar(16, PostUniforms.FrostVignetting);
        Integer(17, GodRaysInScene ? 1 : 0);
        Integer(18, AoSettings.StereoRendering && TaaResolvedThisFrame ? 1 : 0);
    }
}
