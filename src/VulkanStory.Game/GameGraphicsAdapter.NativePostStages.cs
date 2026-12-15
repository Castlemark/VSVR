using VulkanStory.Render.Vulkan;
using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

// Direct bloom/god-ray/luma migration from VulkanClientPlatform.NativePostFinal.cs.
// Baseline 386e0d05386d0b228b439d09aeca851428f7bbf3; shader/resource layouts retained.
internal sealed partial class GameGraphicsAdapter
{
    // ------------------------------------------------------------------ pass 6: bloom

    private readonly NativeFullscreenPass nativeFindBright =
        new("findbright", new[] { "ambientBloomLevel", "extraBloom" }, new[] { "colorTex", "glowTex" });

    // One instance per blur target: the program is the same, but a pipeline is per target
    // formats, and each instance keeps its own resolved placements.
    private readonly NativeFullscreenPass nativeBlurMedHorizontal =
        new("blur", new[] { "frameSize", "isVertical" }, new[] { "inputTexture" });

    private readonly NativeFullscreenPass nativeBlurMedVertical =
        new("blur", new[] { "frameSize", "isVertical" }, new[] { "inputTexture" });

    private readonly NativeFullscreenPass nativeBlurLowHorizontal =
        new("blur", new[] { "frameSize", "isVertical" }, new[] { "inputTexture" });

    private readonly NativeFullscreenPass nativeBlurLowVertical =
        new("blur", new[] { "frameSize", "isVertical" }, new[] { "inputTexture" });

    /// <summary>
    /// The bloom chain, drawn natively: find-bright into the full-resolution target, then the
    /// two blur ping-pongs at half and quarter resolution. The OpenGL body
    /// (ClientPlatformWindows.OptimumPostBloom) turns blending off for the whole block, sets the
    /// blur's <c>frameSize</c> exactly once - at the full resolution, before the half-resolution
    /// pair, and never again for the quarter-resolution pair - and puts the viewport and
    /// blending back at the end. All of that is reproduced here, the stale <c>frameSize</c>
    /// included: it is what the vanilla image is made of, not a bug to fix.
    /// </summary>
    /// <param name="scene">Completed reconstructed scene texture identifier.</param>
    /// <param name="glow">Matching glow texture identifier.</param>
    internal void RenderBloomPost(int scene, int glow)
    {
        if (!GameFrameBindings.RenderBloom(platform!)) return;
        using var gpuSection = BeginOpenXrPostGpuSection("xr_post_bloom");

        List<FrameBufferRef> buffers = platform!.FrameBuffers;
        ShaderProgramFindbright findbright = ShaderPrograms.Findbright;
        ShaderProgramBlur blur = ShaderPrograms.Blur;
        FrameBufferRef? findBrightTarget = NativePostTarget(buffers, FindBrightIndex);
        FrameBufferRef? medHorizontal = NativePostTarget(buffers, BlurHorizontalMedResIndex);
        FrameBufferRef? medVertical = NativePostTarget(buffers, BlurVerticalMedResIndex);
        FrameBufferRef? lowHorizontal = NativePostTarget(buffers, BlurHorizontalLowResIndex);
        FrameBufferRef? lowVertical = NativePostTarget(buffers, BlurVerticalLowResIndex);

        if (!NativeProgramUsable(findbright) || !NativeProgramUsable(blur) ||
            findBrightTarget == null || medHorizontal == null || medVertical == null ||
            lowHorizontal == null || lowVertical == null)
        {
            LegacyBloom(scene, glow);
            return;
        }

        NativePipeline? bright = NativePipelineFor(nativeFindBright, findbright, findBrightTarget.FboId);
        NativePipeline? medH = NativePipelineFor(nativeBlurMedHorizontal, blur, medHorizontal.FboId);
        NativePipeline? medV = NativePipelineFor(nativeBlurMedVertical, blur, medVertical.FboId);
        NativePipeline? lowH = NativePipelineFor(nativeBlurLowHorizontal, blur, lowHorizontal.FboId);
        NativePipeline? lowV = NativePipelineFor(nativeBlurLowVertical, blur, lowVertical.FboId);
        if (bright == null || medH == null || medV == null || lowH == null || lowV == null)
        {
            LegacyBloom(scene, glow);
            return;
        }

        int postWidth = findBrightTarget.Width;
        int postHeight = findBrightTarget.Height;

        // The block's blend state, left where the OpenGL body leaves it, outside the passes.
        ToggleBlend(false, EnumBlendMode.Standard);

        if (BeginNativePostPass("Post/" + FindBrightIndex, findBrightTarget.FboId, stackalloc int[] { scene, glow },
                transient: true))
        {
            RequireDevice().WriteNative(bright, nativeFindBright.Uniforms[0], NativeAmbientBloomLevel());
            RequireDevice().WriteNative(bright, nativeFindBright.Uniforms[1], PostUniforms.ExtraBloom);
            RequireDevice().DrawNativeFullscreen(bright, stackalloc NativeTexture[]
            {
                new NativeTexture(nativeFindBright.Samplers[0], scene),
                new NativeTexture(nativeFindBright.Samplers[1], glow),
            });
        }
        RequireDevice().EndNativePass();

        // frameSize is the full-resolution value the OpenGL body sets once here and reuses for
        // all four blur draws, including the two that write a quarter-resolution target.
        float blurWidth = postWidth;
        float blurHeight = postHeight;

        NativeBlurStep(medH, nativeBlurMedHorizontal, "Post/" + BlurHorizontalMedResIndex,
            medHorizontal.FboId, findBrightTarget.ColorTextureIds[0], vertical: 0, blurWidth, blurHeight);
        NativeBlurStep(medV, nativeBlurMedVertical, "Post/" + BlurVerticalMedResIndex,
            medVertical.FboId, medHorizontal.ColorTextureIds[0], vertical: 1, blurWidth, blurHeight);
        NativeBlurStep(lowH, nativeBlurLowHorizontal, "Post/" + BlurHorizontalLowResIndex,
            lowHorizontal.FboId, medVertical.ColorTextureIds[0], vertical: 0, blurWidth, blurHeight);
        NativeBlurStep(lowV, nativeBlurLowVertical, "Post/" + BlurVerticalLowResIndex,
            lowVertical.FboId, lowHorizontal.ColorTextureIds[0], vertical: 1, blurWidth, blurHeight);

        // What the rest of the frame inherits from this block on the OpenGL body.
        Viewport(postWidth, postHeight);
        ToggleBlend(true, EnumBlendMode.Standard);
    }

    private void NativeBlurStep(NativePipeline pipeline, NativeFullscreenPass pass, string name,
        int framebufferId, int input, int vertical, float frameWidth, float frameHeight)
    {
        if (BeginNativePostPass(name, framebufferId, stackalloc int[] { input }, transient: true))
        {
            RequireDevice().WriteNative(pipeline, pass.Uniforms[0], frameWidth, frameHeight);
            RequireDevice().WriteNative(pipeline, pass.Uniforms[1], vertical);
            RequireDevice().DrawNativeFullscreen(pipeline, stackalloc NativeTexture[] { new(pass.Samplers[0], input) });
        }
        RequireDevice().EndNativePass();
    }

    // --------------------------------------------------------------- pass 7: god rays

    private readonly NativeFullscreenPass nativeGodRays = new("godrays",
        new[]
        {
            "invFrameSizeIn", "maxGodRaySamples", "sunPosScreenIn", "sunPos3dIn",
            "playerViewVector", "dusk", "iGlobalTimeIn", "useRayMask", "outerRing",
        },
        new[] { "inputTexture", "glowParts", "rayMask" });

    private static readonly ulong godRayCoverageFrame = HeadlessHarnessOptions.KeepWindowHidden &&
        HeadlessHarnessOptions.Stereo && ulong.TryParse(Environment.GetEnvironmentVariable(
            "VULKANSTORY_HEADLESS_GOD_RAY_COVERAGE_FRAME"), out ulong selectedFrame) ? selectedFrame : 0;
    private object? godRayCoverageLeft, godRayCoverageRight;

    /// <summary>
    /// God rays, drawn natively into the half-resolution target. The OpenGL body
    /// (ClientPlatformWindows.OptimumPostGodRays) toggles no blend of its own, so the draw runs
    /// with whatever the steps before it left - blending on in the source-alpha mode, which the
    /// shader's <c>outColor.a = 1</c> makes indistinguishable from blending off. The pipeline
    /// states that mode outright rather than inheriting a tracked one, and the viewport reset the
    /// body ends with stays, outside the pass.
    ///
    /// <c>sunPos3dIn</c> comes from <c>PostUniforms.LightPosition3D</c> here and from
    /// <c>SunPosition3D</c> in the final composition: two different fields behind one uniform
    /// name, as on the OpenGL body.
    /// </summary>
    /// <param name="scene">Scene colour on the same sampling grid as the glow input.</param>
    /// <param name="glow">Matching scene glow input.</param>
    /// <param name="requirePipeline">Wait for first-use pipelines and fail when required pre-SR lighting cannot draw.</param>
    internal void RenderGodRaysPost(int scene, int glow, bool requirePipeline = false)
    {
        if (!GameFrameBindings.RenderGodRays(platform!)) return;
        // The pre-reconstruction path already measures this draw and its composite together.
        using var gpuSection = requirePipeline ? default : BeginOpenXrPostGpuSection("xr_post_god_rays");
        var renderer = RequireDevice();
        bool stereo = !requirePipeline && renderer.TerrainEyeIndex is 0 or 1;

        List<FrameBufferRef> buffers = platform!.FrameBuffers;
        ShaderProgramGodrays godrays = ShaderPrograms.Godrays;
        FrameBufferRef? target = NativePostTarget(buffers, GodRaysIndex);
        if (!NativeProgramUsable(godrays) || target == null)
        {
            if (requirePipeline || stereo)
                throw new InvalidOperationException("Required scene god-ray shader or target is unavailable.");
            LegacyGodRays(scene, glow, requirePipeline);
            return;
        }

        NativePipeline? pipeline = NativePostPipeline(nativeGodRays, godrays, target.FboId, 1u,
            NativeStandardBlend(), depthTest: false, depthWrite: false, CompareOp.Less);
        if (pipeline == null)
        {
            if (stereo)
                throw new InvalidOperationException("The native stereo god-ray pipeline is unavailable.");
            LegacyGodRays(scene, glow, requirePipeline);
            return;
        }

        FrameBufferRef postTarget = buffers[FindBrightIndex];
        FrameBufferRef inputTarget = requirePipeline ? buffers[PrimaryIndex] : postTarget;
        var outerRing = stereo && postSettings!.Settings.OpenXrFoveatedGodRays
            ? renderer.XrOuterRingForEffect(target.FboId) : default;
        if (outerRing.Z > 0 && !nativeGodRays.Uniforms[8].IsPresent)
            throw new InvalidOperationException("OpenXR god-ray foveation requires the matching native shader pack.");
        int mask = 0;
        if (stereo)
        {
            if (!nativeGodRays.Samplers[2].IsPresent || !nativeGodRays.Uniforms[7].IsPresent)
                throw new InvalidOperationException("Stereo god rays require the matching native shader pack.");
            mask = renderer.BuildGodRayMask(scene, glow);
        }
        bool drawn = false;
        float globalTime = 0;
        try
        {
            if (BeginNativePostPass("Post/" + GodRaysIndex, target.FboId,
                    stereo ? [scene, glow, mask] : [scene, glow], transient: false))
            {
                globalTime = (float)platform!.EllapsedMs / 1000f;
                WriteGodRayUniforms(renderer, pipeline, inputTarget, stereo, nativeGodRays.Uniforms, globalTime, outerRing);
                drawn = renderer.DrawNativeFullscreen(pipeline,
                [
                    new NativeTexture(nativeGodRays.Samplers[0], scene),
                    new NativeTexture(nativeGodRays.Samplers[1], glow),
                    new NativeTexture(nativeGodRays.Samplers[2], stereo ? mask : glow),
                ], requirePipeline || stereo);
            }
        }
        finally
        {
            renderer.EndNativePass();
            Viewport(postTarget.Width, postTarget.Height);
        }
        if (!drawn && (requirePipeline || stereo))
            throw new InvalidOperationException("Required native god-ray pass did not draw: " + renderer.NativeDrawRefusal);
        if (stereo && godRayCoverageFrame != 0 && renderer.LatencyFrameId == godRayCoverageFrame &&
            HeadlessHarnessOptions.FrameDirectory is { } directory)
        {
            ref object? eye = ref (renderer.TerrainEyeIndex == 0 ? ref godRayCoverageLeft : ref godRayCoverageRight);
            if (eye != null) return;
            eye = renderer.CaptureGodRayCoverage(godrays.ProgramId, target.FboId, target.ColorTextureIds[0],
                scene, glow, mask, target.Width, target.Height,
                probe => WriteGodRayUniforms(renderer, probe, inputTarget, true,
                    Array.ConvertAll(nativeGodRays.UniformNames, probe.Uniform), globalTime, outerRing));
            if (godRayCoverageLeft != null && godRayCoverageRight != null)
            {
                System.IO.Directory.CreateDirectory(directory);
                System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "god-ray-coverage.json"),
                    System.Text.Json.JsonSerializer.Serialize(new
                    {
                        deviceFrame = godRayCoverageFrame,
                        sampleCap = GodRaysSampleLimit,
                        taps = "actual glow fetches, including the seed",
                        eyes = new[] { godRayCoverageLeft, godRayCoverageRight },
                    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
        }
    }

    private void WriteGodRayUniforms(VulkanDevice renderer, NativePipeline pipeline, FrameBufferRef inputTarget,
        bool masked, NativeUniform[] uniforms, float globalTime, System.Numerics.Vector4 outerRing)
    {
        // Describe the sampled scene grid, rather than the half-resolution output.
        renderer.WriteNative(pipeline, uniforms[0], 1f / inputTarget.Width, 1f / inputTarget.Height);
        renderer.WriteNative(pipeline, uniforms[1], GodRaysSampleLimit);
        WriteNativeVec3(pipeline, uniforms[2], PostUniforms.SunPositionScreen);
        WriteNativeVec3(pipeline, uniforms[3], PostUniforms.LightPosition3D);
        WriteNativeVec3(pipeline, uniforms[4], PostUniforms.PlayerViewVector);
        renderer.WriteNative(pipeline, uniforms[5], PostUniforms.Dusk);
        renderer.WriteNative(pipeline, uniforms[6], globalTime);
        renderer.WriteNative(pipeline, uniforms[7], masked ? 1 : 0);
        renderer.WriteNative(pipeline, uniforms[8], outerRing.X, outerRing.Y, outerRing.Z, outerRing.W);
    }

    // -------------------------------------------------------- pass 8: FXAA luma or blit

    private readonly NativeFullscreenPass nativeLuma =
        new("luma", Array.Empty<string>(), new[] { "scene" });

    private readonly NativeFullscreenPass nativeLumaBlit =
        new("blit", Array.Empty<string>(), new[] { "scene" });

    /// <summary>
    /// The Luma step, drawn natively. The OpenGL body (ClientPlatformWindows.OptimumPostLuma)
    /// picks the branch on <c>RenderFXAA &amp;&amp; !TaaResolvedThisFrame</c>: the FXAA luma
    /// prepass over the raw jittered Primary colour - bypassing the whole resolved chain - or a
    /// pass-through blit of the chain's scene. Both go into the Luma target, and the Luma case of
    /// <c>LoadFrameBuffer</c> turns blending off without putting it back; the chain's epilogue
    /// does that.
    /// </summary>
    internal void RenderLumaPost(int scene)
    {
        using var gpuSection = BeginOpenXrPostGpuSection("xr_post_luma");
        List<FrameBufferRef> buffers = platform!.FrameBuffers;
        FrameBufferRef? target = NativePostTarget(buffers, LumaIndex);
        FrameBufferRef? primary = NativePostTarget(buffers, PrimaryIndex);
        bool fxaa = GameFrameBindings.RenderFxaa(platform!) && !TaaResolvedThisFrame && !UpscaledThisFrame;
        if (fxaa && VulkanStory.Render.Vulkan.Vr.XrRuntime.ProfileTimedRun) PairWork.FxaaPasses++;
        if (fxaa && (primary == null || primary.ColorTextureIds == null || primary.ColorTextureIds.Length < 1))
        {
            LegacyPostLuma(scene);
            return;
        }

        ShaderProgramBase program = fxaa ? ShaderPrograms.Luma : ShaderPrograms.Blit;
        NativeFullscreenPass pass = fxaa ? nativeLuma : nativeLumaBlit;
        if (!NativeProgramUsable(program) || target == null)
        {
            LegacyPostLuma(scene);
            return;
        }

        NativePipeline? pipeline = NativePipelineFor(pass, program, target.FboId);
        if (pipeline == null)
        {
            LegacyPostLuma(scene);
            return;
        }

        int source = fxaa ? primary!.ColorTextureIds[0] : scene;

        // The Luma case of LoadFrameBuffer turns blending off and leaves it off.
        Stated.SetBlendEnabled(false);
        if (BeginNativePostPass("Post/" + LumaIndex, target.FboId, [source], transient: false))
        {
            RequireDevice().DrawNativeFullscreen(pipeline, [new NativeTexture(pass.Samplers[0], source)], requirePipeline: true);
        }
        RequireDevice().EndNativePass();
    }

}
