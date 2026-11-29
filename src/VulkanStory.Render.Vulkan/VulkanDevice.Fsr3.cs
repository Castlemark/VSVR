using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using Silk.NET.Vulkan;
using VulkanStory.Contracts;

namespace VulkanStory.Render.Vulkan;

/// <summary>FidelityFX SR/interpolation command recording and presentation-orientation conversion.</summary>
public sealed unsafe partial class VulkanDevice
{
    private int _fsr3ReactiveProgram, _fsr3ReactiveTexture;
    private int _fsr3CompositionProgram, _fsr3CompositionClearProgram, _fsr3CompositionTexture;
    private int _fsr3MaterialReactiveSource;
    private ulong _fsr3MaterialReactiveFrameId, _fsr3CompositionFrameId;

    /// <summary>Frame owning material reactivity after scene writers and before the sky coverage pass.</summary>
    internal ulong Fsr3MaterialReactiveFrameId => _fsr3MaterialReactiveFrameId;
    /// <summary>Actual SDK composition mask ID after this frame's mask production, or zero before it.</summary>
    internal int Fsr3CompositionTexture => _fsr3CompositionFrameId == LatencyFrameId ? _fsr3CompositionTexture : 0;

    /// <summary>Captures material reactivity while B is separate from FSR's composition coverage.</summary>
    /// <param name="sourceMotionId">Current frame's packed RGBA16F scene motion attachment.</param>
    internal void CaptureFsr3MaterialReactive(int sourceMotionId)
    {
        _fsr3MaterialReactiveFrameId = 0;
        _fsr3MaterialReactiveSource = 0;
        _fsr3CompositionFrameId = 0;
        if (!_frameActive || LatencyFrameId == 0 ||
            _textures.Get(sourceMotionId) is not { Format: Format.R16G16B16A16Sfloat } source)
            throw new InvalidOperationException("FSR3 material-reactive capture requires the current packed scene motion attachment.");
        PrepareFsr3Reactive(sourceMotionId, source);
        _fsr3MaterialReactiveSource = sourceMotionId;
        _fsr3MaterialReactiveFrameId = LatencyFrameId;
    }

    /// <summary>Extracts the pre-composition motion attachment's material reactive channel into an SDK-readable mask.</summary>
    /// <remarks>The device owns one reusable mask; resize retires its old image on the existing frame timeline.</remarks>
    private VulkanTexture PrepareFsr3Reactive(int sourceId, VulkanTexture source)
    {
        if (_textures.Get(_fsr3ReactiveTexture) is not { } mask || mask.Width != source.Width || mask.Height != source.Height)
        {
            if (_fsr3ReactiveTexture != 0) DeleteTexture(_fsr3ReactiveTexture);
            _fsr3ReactiveTexture = CreateUpscaleTexture((int)source.Width, (int)source.Height, Format.R8Unorm, true);
            mask = _textures.Get(_fsr3ReactiveTexture)!;
        }
        if (_fsr3ReactiveProgram == 0)
        {
            _fsr3ReactiveProgram = CreateComputeProgram("""
                #version 450
                layout(local_size_x=8, local_size_y=8) in;
                layout(set=0,binding=0) uniform sampler2D motion;
                layout(set=0,binding=1,r8) writeonly uniform image2D reactive;
                void main() {
                    ivec2 pixel = ivec2(gl_GlobalInvocationID.xy);
                    if (any(greaterThanEqual(pixel, imageSize(reactive)))) return;
                    // Capture actual material reactivity before composition adds
                    // coverage. The SDK performs its own reactive dilation.
                    float value = texelFetch(motion, pixel, 0).b;
                    if (isnan(value) || isinf(value)) value = 0.9;
                    value = clamp(value, 0.0, 0.9);
                    imageStore(reactive, pixel, vec4(value));
                }
                """, "fsr3-reactive", [new(0, ComputeSlotKind.Sampled), new(1, ComputeSlotKind.Storage)]);
            if (_fsr3ReactiveProgram == 0) throw new InvalidOperationException("FSR3 reactive-mask shader did not compile.");
        }
        if (!RecordComputePass(new ComputePassDeclaration
        {
            Name = "FSR3 reactive mask", ProgramId = _fsr3ReactiveProgram,
            Bindings = [new(0, sourceId, ComputeAccess.Sampled), new(1, _fsr3ReactiveTexture, ComputeAccess.StorageWrite)],
            Dispatches = [ComputeDispatch.Covering(1)],
        })) throw new InvalidOperationException("FSR3 reactive-mask extraction failed.");
        return mask;
    }

    /// <summary>Produces independent composition coverage, explicitly clearing frames with no transparency.</summary>
    private VulkanTexture PrepareFsr3Composition(in UpscalerFrame frame, VulkanTexture color)
    {
        _fsr3CompositionFrameId = 0;
        if (_textures.Get(_fsr3CompositionTexture) is not { } mask || mask.Width != color.Width || mask.Height != color.Height)
        {
            if (_fsr3CompositionTexture != 0) DeleteTexture(_fsr3CompositionTexture);
            _fsr3CompositionTexture = CreateUpscaleTexture((int)color.Width, (int)color.Height, Format.R8Unorm, true);
            mask = _textures.Get(_fsr3CompositionTexture)!;
        }
        if (frame.HasComposition)
        {
            if (_textures.Get(frame.Composition) is not { Format: Format.R16Sfloat } reveal ||
                reveal.Width != color.Width || reveal.Height != color.Height)
                throw new InvalidOperationException("FSR3 composition requires matching current-frame R16F revealage.");
            if (_fsr3CompositionProgram == 0)
            {
                _fsr3CompositionProgram = CreateComputeProgram("""
                    #version 450
                    layout(local_size_x=8, local_size_y=8) in;
                    layout(set=0,binding=0) uniform sampler2D revealage;
                    layout(set=0,binding=1,r8) writeonly uniform image2D composition;
                    void main() {
                        ivec2 pixel = ivec2(gl_GlobalInvocationID.xy);
                        if (any(greaterThanEqual(pixel, imageSize(composition)))) return;
                        float coverage = 1.0 - texelFetch(revealage, pixel, 0).r;
                        if (isnan(coverage) || isinf(coverage)) coverage = 1.0;
                        imageStore(composition, pixel, vec4(clamp(coverage, 0.0, 1.0)));
                    }
                    """, "fsr3-composition", [new(0, ComputeSlotKind.Sampled), new(1, ComputeSlotKind.Storage)]);
                if (_fsr3CompositionProgram == 0) throw new InvalidOperationException("FSR3 composition-mask shader did not compile.");
            }
            if (!RecordComputePass(new ComputePassDeclaration
            {
                Name = "FSR3 composition mask", ProgramId = _fsr3CompositionProgram,
                Bindings = [new(0, frame.Composition, ComputeAccess.Sampled), new(1, _fsr3CompositionTexture, ComputeAccess.StorageWrite)],
                Dispatches = [ComputeDispatch.Covering(1)],
            })) throw new InvalidOperationException("FSR3 composition-mask extraction failed.");
        }
        else
        {
            if (_fsr3CompositionClearProgram == 0)
            {
                _fsr3CompositionClearProgram = CreateComputeProgram("""
                    #version 450
                    layout(local_size_x=8, local_size_y=8) in;
                    layout(set=0,binding=0,r8) writeonly uniform image2D composition;
                    void main() {
                        ivec2 pixel = ivec2(gl_GlobalInvocationID.xy);
                        if (any(greaterThanEqual(pixel, imageSize(composition)))) return;
                        imageStore(composition, pixel, vec4(0.0));
                    }
                    """, "fsr3-composition-clear", [new(0, ComputeSlotKind.Storage)]);
                if (_fsr3CompositionClearProgram == 0) throw new InvalidOperationException("FSR3 composition-mask clear shader did not compile.");
            }
            if (!RecordComputePass(new ComputePassDeclaration
            {
                Name = "FSR3 composition mask clear", ProgramId = _fsr3CompositionClearProgram,
                Bindings = [new(0, _fsr3CompositionTexture, ComputeAccess.StorageWrite)],
                Dispatches = [ComputeDispatch.Covering(0)],
            })) throw new InvalidOperationException("FSR3 composition-mask clear failed.");
        }
        _fsr3CompositionFrameId = LatencyFrameId;
        return mask;
    }

    /// <summary>Converts motion, transitions reconstruction inputs/output and records native FidelityFX SR dispatch.</summary>
    /// <returns>Zero on bridge success, or the local/native failure code.</returns>
    internal int EvaluateFsr3(Fsr3Native api, nint context, int motionRg,
        in UpscalerFrame frame, bool firstFrame)
    {
        using GpuSection gpuSection = BeginGpuSection("upscale_fsr3");
        if (!_frameActive) return -3;
        VulkanTexture? color = _textures.Get(frame.Color), depth = _textures.Get(frame.Depth),
            sourceMotion = _textures.Get(frame.Motion), motion = _textures.Get(motionRg),
            output = _textures.Get(frame.Output);
        if (color == null || depth == null || sourceMotion == null || motion == null || output == null) return -4;
        // A post-OIT B extraction would turn persistent cloud coverage into
        // history rejection again. Require the material producer's exact frame.
        int materialMotion = frame.MaterialMotionSource > 0 ? frame.MaterialMotionSource : frame.Motion;
        if (_fsr3MaterialReactiveFrameId != LatencyFrameId || _fsr3MaterialReactiveSource != materialMotion ||
            _textures.Get(_fsr3ReactiveTexture) is not { Format: Format.R8Unorm } reactive ||
            reactive.Width != color.Width || reactive.Height != color.Height) return -5;
        CommandBuffer commands = Commands;
        if (!PrepareUpscalerMotion(sourceMotion, motion, color.Width, color.Height, commands)) return -4;
        VulkanTexture composition = PrepareFsr3Composition(frame, color);
        commands = Commands;
        RequireUpscalerInputs(commands, color, depth, motion);
        _textures.Require(_barriers, commands, reactive, ResourceUsage.SampleExternal);
        _textures.Require(_barriers, commands, composition, ResourceUsage.SampleExternal);
        FlushUpscalerOutput(commands, output);
        var args = new Fsr3Frame
        {
            Commands = (nint)commands.Handle,
            Color = ProviderImages.Fsr3(color), Depth = ProviderImages.Fsr3(depth),
            Motion = ProviderImages.Fsr3(motion), Output = ProviderImages.Fsr3(output),
            Reactive = ProviderImages.Fsr3(reactive),
            Composition = ProviderImages.Fsr3(composition),
            JitterX = frame.Temporal.JitterX, JitterY = frame.Temporal.JitterY,
            DeltaMs = frame.Temporal.DeltaTimeMs,
            NearPlane = frame.Temporal.NearPlane, FarPlane = frame.Temporal.FarPlane,
            FovRadians = frame.Temporal.FovRadians,
            Reset = firstFrame || frame.Temporal.Reset ? 1u : 0u,
        };
        RecordUpscalerInputs(motionRg, _fsr3ReactiveTexture);
        int result = api.Evaluate(context, &args);
        _dynamicState.Invalidate();
        return result;
    }

    /// <summary>Prepares interpolation inputs in the selected presentation orientation and records FidelityFX frame generation.</summary>
    internal int EvaluateFsr3FrameGeneration(Fsr3Native api, nint context,
        int backbufferId, int depthId, int motionId, int motionRgId, int hudlessId,
        int uiId, int uprightSceneId, int uprightUiId, int uprightDepthId,
        int uprightMotionId, int uprightOutputId, int outputId,
        in TemporalProviderFrame temporal, ulong frameId)
    {
        using GpuSection gpuSection = BeginGpuSection("fg_fsr3_dispatch");
        bool direct = Fsr3DirectPresentation;
        if (!_frameActive || (!direct && Fsr3ProxyContext == 0)) return -3;
        VulkanTexture? backbuffer = _textures.Get(backbufferId);
        VulkanTexture? depth = _textures.Get(depthId);
        VulkanTexture? sourceMotion = _textures.Get(motionId);
        VulkanTexture? motion = _textures.Get(motionRgId);
        VulkanTexture? hudless = hudlessId > 0 ? _textures.Get(hudlessId) : null;
        VulkanTexture? ui = _textures.Get(uiId);
        VulkanTexture? uprightScene = _textures.Get(uprightSceneId);
        VulkanTexture? uprightUi = _textures.Get(uprightUiId);
        VulkanTexture? uprightDepth = _textures.Get(uprightDepthId);
        VulkanTexture? uprightMotion = _textures.Get(uprightMotionId);
        VulkanTexture? uprightOutput = direct ? _textures.Get(uprightOutputId) : null;
        VulkanTexture? output = direct ? _textures.Get(outputId) : null;
        if (backbuffer == null || depth == null || sourceMotion == null || motion == null || ui == null ||
            hudless == null || uprightScene == null || uprightUi == null ||
            uprightDepth == null || uprightMotion == null) return -4;
        if (direct && (uprightOutput == null || output == null ||
            uprightOutput.Format != Format.R8G8B8A8Unorm)) return -4;
        if (backbuffer.Format != Format.R8G8B8A8Unorm || ui.Format != Format.R8G8B8A8Unorm ||
            backbuffer.Width != ui.Width || backbuffer.Height != ui.Height) return -4;
        if (!temporal.HasInverseView) return -4;
        ReadOnlySpan<float> inverseView = temporal.InverseView.Span;

        CommandBuffer commands = Commands;
        _targets.FlushAllPendingClears(commands);
        _targets.EndRendering(commands);
        if (!PrepareUpscalerMotion(sourceMotion, motion, depth.Width, depth.Height, commands)) return -4;
        // The Vulkan renderer keeps GL-oriented offscreen images and flips them only
        // in BlitPresentPath. FFX reads these images directly, while its proxy's
        // presentColor is already upright. All four inputs must share that latter
        // orientation or every generated frame is vertically inverted.
        if (!FlipFrameGenerationInput(commands, hudless, uprightScene) ||
            !FlipFrameGenerationInput(commands, ui, uprightUi) ||
            !FlipFrameGenerationInput(commands, depth, uprightDepth) ||
            !FlipFrameGenerationInput(commands, motion, uprightMotion)) return -5;
        _textures.Require(_barriers, commands, backbuffer, ResourceUsage.SampleExternal);
        _textures.Require(_barriers, commands, uprightScene, ResourceUsage.SampleExternal);
        _textures.Require(_barriers, commands, uprightUi, ResourceUsage.SampleExternal);
        _textures.Require(_barriers, commands, uprightDepth, ResourceUsage.SampleExternal);
        _textures.Require(_barriers, commands, uprightMotion, ResourceUsage.SampleExternal);
        if (direct) _textures.Require(_barriers, commands, uprightOutput!, ResourceUsage.StorageWriteExternal);
        _barriers.Flush(commands);

        var frame = new Fsr3FgFrame
        {
            Commands = (nint)commands.Handle,
            Color = ProviderImages.Fsr3(direct ? uprightScene : backbuffer), Depth = ProviderImages.Fsr3(uprightDepth),
            Motion = ProviderImages.Fsr3(uprightMotion), Ui = ProviderImages.Fsr3(uprightUi),
            Hudless = ProviderImages.Fsr3(uprightScene),
            Output = direct ? ProviderImages.Fsr3(uprightOutput!) : default,
            SwapchainContext = Fsr3ProxyContext,
            JitterX = temporal.JitterX, JitterY = -temporal.JitterY,
            DeltaMs = temporal.DeltaTimeMs, NearPlane = temporal.NearPlane,
            FarPlane = temporal.FarPlane, FovRadians = temporal.FovRadians,
            FrameId = frameId, Reset = frameId == 1 || temporal.Reset ? 1u : 0u,
            CameraPosX = temporal.PlayerPositionX, CameraPosY = temporal.PlayerPositionY,
            CameraPosZ = temporal.PlayerPositionZ,
            CameraUpX = inverseView[4], CameraUpY = inverseView[5], CameraUpZ = inverseView[6],
            CameraRightX = inverseView[0], CameraRightY = inverseView[1], CameraRightZ = inverseView[2],
            CameraForwardX = -inverseView[8], CameraForwardY = -inverseView[9],
            CameraForwardZ = -inverseView[10],
        };
        int result = direct ? api.EvaluateDirectFrameGeneration(context, &frame) :
            api.EvaluateFrameGeneration(context, &frame);
        _dynamicState.Invalidate();
        // Return interpolation to the renderer's GL-oriented offscreen space.
        // The ordinary present blit then performs the same single Y flip as it
        // does for real frames. UI is composed by the host before enqueueing.
        if (result == 0 && direct && !FlipFrameGenerationInput(commands, uprightOutput!, output!)) return -5;
        return result;
    }

    /// <summary>Records a vertically reversed blit between compatible interpolation textures.</summary>
    private bool FlipFrameGenerationInput(CommandBuffer commands, VulkanTexture source, VulkanTexture destination)
    {
        if (source.Format != destination.Format || source.Width != destination.Width ||
            source.Height != destination.Height) return false;
        if ((_context.OptimalFormatFeatures(source.Format) &
             (FormatFeatureFlags.BlitSrcBit | FormatFeatureFlags.BlitDstBit)) !=
            (FormatFeatureFlags.BlitSrcBit | FormatFeatureFlags.BlitDstBit)) return false;
        _textures.Require(_barriers, commands, source, ResourceUsage.TransferSrc);
        _textures.Require(_barriers, commands, destination, ResourceUsage.TransferDst);
        _barriers.Flush(commands);
        ImageAspectFlags aspect = source.Aspect;
        var region = new ImageBlit
        {
            SrcSubresource = new ImageSubresourceLayers(aspect, 0, 0, 1),
            DstSubresource = new ImageSubresourceLayers(aspect, 0, 0, 1),
        };
        region.SrcOffsets.Element0 = new Offset3D(0, (int)source.Height, 0);
        region.SrcOffsets.Element1 = new Offset3D((int)source.Width, 0, 1);
        region.DstOffsets.Element0 = new Offset3D(0, 0, 0);
        region.DstOffsets.Element1 = new Offset3D((int)destination.Width,
            (int)destination.Height, 1);
        _context.Api.CmdBlitImage(commands, source.Image, ImageLayout.TransferSrcOptimal,
            destination.Image, ImageLayout.TransferDstOptimal, 1, &region, Filter.Nearest);
        return true;
    }
}
