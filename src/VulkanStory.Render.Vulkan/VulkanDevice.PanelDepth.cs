using Silk.NET.Vulkan;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    // UI clears its own depth between layers. Keep the submitted depth separate and
    // collect the last visible fragment at each pixel across all those clears.
    private sealed class PanelDepth
    {
        internal int Output, Depth, Panels, ReciprocalDistance;
        internal float Near, Far;
        internal bool HasPanels;
    }

    private readonly PanelDepth[] panelDepth = [new(), new()];
    private int panelDepthProgram, menuDepthProgram, stockUiDepthProgram;

    internal bool TryComposeOpenXrUi(int color, int width, int height)
    {
        int eye = directEye;
        if (!OpenXrSubmitReprojectionData || eye < 0 || _defaultRedirect != 0 || OpenXr is not { } xr ||
            _defaultFramebuffer != openXrEyes[eye].Framebuffer) return false;
        int target = PanelTarget(xr, eye);
        if (target == 0) return false;
        try
        {
            if (stockUiDepthProgram == 0)
            {
                var vertex = new ShaderStageDefinition { Type = ShaderStageType.VertexShader, Code = """
                    #version 330 core
                    out vec2 uv;
                    void main() {
                        uv = vec2(float((gl_VertexID & 1) << 1), float(gl_VertexID & 2));
                        gl_Position = vec4(2.0 * uv - 1.0, 0.0, 1.0);
                    }
                    """ };
                // Stock screen-space artwork has zero disparity. Transparent pixels keep
                // scene depth; the later stereo HUD overwrites only its own coverage.
                var fragment = new ShaderStageDefinition { Type = ShaderStageType.FragmentShader, Code = """
                    #version 330 core
                    uniform sampler2D uiTex;
                    uniform float inverseFar;
                    in vec2 uv;
                    layout(location=0) out vec4 artwork;
                    layout(location=1) out float visibleDistance;
                    void main() {
                        artwork = texture(uiTex, uv);
                        if (artwork.a == 0.0 && all(equal(artwork.rgb, vec3(0.0)))) discard;
                        visibleDistance = inverseFar;
                    }
                    """ };
                if (!CompileShader(vertex) || !CompileShader(fragment)) return false;
                stockUiDepthProgram = LinkProgram(new ShaderProgramDefinition("xr-stock-ui-depth", vertex, fragment, null, null));
                if (stockUiDepthProgram == 0) return false;
            }
            var pipeline = RequestNativePipeline(new NativePipelineDescription
            {
                ProgramId = stockUiDepthProgram, Targets = NativeTargetFormats(target, 3)!,
                Blend = [AttachmentBlend.For(true, RenderBlendMode.PremultipliedAlpha), AttachmentBlend.Default],
                DepthTest = false, DepthWrite = false, Cull = CullModeFlags.None
            }, out _);
            if (pipeline == null) return false;
            WriteNative(pipeline, pipeline.Uniform("inverseFar"), 1f / panelDepth[eye].Far);
            return BeginNativePass(new NativePassDescription
            {
                Name = "XR/StockUI", FramebufferId = target, ColorSlots = 3,
                Reads = [color], ViewportWidth = width, ViewportHeight = height
            }) && DrawNativeFullscreen(pipeline, [new NativeTexture(pipeline.Sampler("uiTex"), color)], requirePipeline: true);
        }
        finally { EndNativePass(); }
    }

    private bool PrepareProjectionDepth(XrRuntime xr, int eye, float near, float far)
    {
        if (xr is not SimulatedXrRuntime && xr.DepthImage(eye).Handle == 0) return false;
        var state = panelDepth[eye];
        var (width, height) = xr.EyeExtent(eye);
        state.HasPanels = false;
        state.Near = near;
        state.Far = far;
        try
        {
            if (state.Depth == 0) state.Depth = _textures.Create((uint)width, (uint)height, Format.D32Sfloat);
            if (state.Output == 0) state.Output = CreateFramebuffer(width, height);
            _targets.Attach(state.Output, -1, state.Depth);
            if (xr is SimulatedXrRuntime) _targets.Attach(state.Output, 0, _defaultColor);
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    private int PanelTarget(XrRuntime xr, int eye)
    {
        if (!xr.Depth.Valid(eye, xr.SessionGeneration)) return 0;
        var state = panelDepth[eye];
        if (state.HasPanels) return state.Panels;
        try
        {
            if (menuDepthProgram == 0) menuDepthProgram = LinkMenuProjection(false, true);
            var (width, height) = xr.EyeExtent(eye);
            if (state.ReciprocalDistance == 0)
                state.ReciprocalDistance = _textures.Create((uint)width, (uint)height, Format.R32Sfloat);
            if (state.Panels == 0) state.Panels = CreateFramebuffer(width, height);
            _targets.Attach(state.Panels, -1, _defaultDepth);
            _targets.Attach(state.Panels, 1, state.ReciprocalDistance);
            _targets.Attach(state.Panels, 0, _defaultColor);
            ClearNativeColor(state.Panels, 1, 0, 0, 0, 0);
            state.HasPanels = true;
            return state.Panels;
        }
        catch (InvalidOperationException)
        {
            xr.Depth.Invalidate(eye);
            return 0;
        }
    }

    private void FinishProjectionDepth(XrRuntime xr, int eye)
    {
        if (!xr.Depth.Valid(eye, xr.SessionGeneration)) return;
        var state = panelDepth[eye];
        if (state.HasPanels && !ResolvePanelDepth(state, xr.EyeExtent(eye)))
        {
            xr.Depth.Invalidate(eye);
            return;
        }
        if (xr is SimulatedXrRuntime) return;
        var image = xr.DepthImage(eye);
        if (image.Handle == 0)
        {
            xr.Depth.Invalidate(eye);
            return;
        }
        var source = _textures.Get(state.Depth)!;
        if (!openXrDepthImages.TryGetValue(image.Handle, out var destination))
        {
            destination = new VulkanTexture(_context)
            {
                BorrowedImage = true, Image = image, Width = source.Width, Height = source.Height,
                Format = Format.D32Sfloat, Aspect = ImageAspectFlags.DepthBit, Layers = 1, MipLevels = 1,
                Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.DepthStencilAttachmentBit
            };
            openXrDepthImages.Add(image.Handle, destination);
        }
        _targets.EndPass(Commands);
        _targets.EndRendering(Commands);
        _targets.FlushPendingClears(Commands, source);
        destination.Sync.Reset(PipelineStageFlags2.AllCommandsBit);
        _textures.Require(_barriers, Commands, source, ResourceUsage.TransferSrc);
        _textures.Require(_barriers, Commands, destination, ResourceUsage.TransferDst);
        _barriers.Flush(Commands);
        ImageCopy region = new()
        {
            SrcSubresource = new(ImageAspectFlags.DepthBit, 0, 0, 1),
            DstSubresource = new(ImageAspectFlags.DepthBit, 0, 0, 1),
            Extent = new(source.Width, source.Height, 1)
        };
        _context.Api.CmdCopyImage(Commands, source.Image, ImageLayout.TransferSrcOptimal,
            image, ImageLayout.TransferDstOptimal, 1, &region);
        _textures.Require(_barriers, Commands, destination, ResourceUsage.DepthWrite);
        _barriers.Flush(Commands);
        if (xr is OpenXrRuntime real && real.MotionImage(eye).Handle != 0)
            FinishOpenXrMotion(real, eye, state);
    }

    private bool ResolvePanelDepth(PanelDepth state, (int Width, int Height) size)
    {
        try
        {
            if (panelDepthProgram == 0)
            {
                var vertex = new ShaderStageDefinition { Type = ShaderStageType.VertexShader, Code = """
                    #version 330 core
                    void main() {
                        vec2 p = vec2(float((gl_VertexID & 1) << 2), float((gl_VertexID & 2) << 1)) - vec2(1.0);
                        gl_Position = vec4(p, 0.0, 1.0);
                    }
                    """ };
                var fragment = new ShaderStageDefinition { Type = ShaderStageType.FragmentShader, Code = """
                    #version 330 core
                    uniform sampler2D panelDistance;
                    uniform vec2 depthEncoding;
                    void main() {
                        float reciprocal = texelFetch(panelDistance, ivec2(gl_FragCoord.xy), 0).r;
                        if (reciprocal == 0.0) discard;
                        gl_FragDepth = clamp(depthEncoding.x - depthEncoding.y * reciprocal, 0.0, 1.0);
                    }
                    """ };
                if (!CompileShader(vertex) || !CompileShader(fragment)) return false;
                panelDepthProgram = LinkProgram(new ShaderProgramDefinition("xr-panel-depth", vertex, fragment, null, null));
                if (panelDepthProgram == 0) return false;
            }
            var pipeline = RequestNativePipeline(new NativePipelineDescription
            {
                ProgramId = panelDepthProgram, Targets = NativeTargetFormats(state.Output, 0)!,
                DepthTest = true, DepthWrite = true, DepthCompare = CompareOp.Always
            }, out _);
            if (pipeline == null) return false;
            float scale = state.Far / (state.Far - state.Near);
            WriteNative(pipeline, pipeline.Uniform("depthEncoding"), scale, scale * state.Near);
            return BeginNativePass(new NativePassDescription
            {
                Name = "XR/PanelDepth", FramebufferId = state.Output, ColorSlots = 0,
                Reads = [state.ReciprocalDistance], ViewportWidth = size.Width, ViewportHeight = size.Height
            }) && DrawNativeFullscreen(pipeline, [new NativeTexture(pipeline.Sampler("panelDistance"),
                state.ReciprocalDistance, SamplerState.Default with { MinFilter = Filter.Nearest, MagFilter = Filter.Nearest })],
                requirePipeline: true);
        }
        catch (InvalidOperationException) { return false; }
        finally { EndNativePass(); }
    }
}
