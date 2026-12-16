using Silk.NET.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    internal bool OpenXrEnabled { get; set; }
    internal bool OpenXrHalfRate { get; set; }
    internal bool OpenXrFoveationEnabled { get; set; }
    internal bool OpenXrSimulated { get; set; }
    internal (int Width, int Height) OpenXrSimulatedEyeSize { get; set; }
    internal (int Width, int Height) OpenXrSimulatedRightEyeSize { get; set; }
    internal XrRuntime? OpenXr { get; private set; }
    internal bool SuppressOpenXrDesktopMirror => OpenXr is OpenXrRuntime { Running: true };
    internal bool OpenXrDesktopMirrorBypassedThisFrame { get; private set; }
    internal string OpenXrStatus => OpenXr is { } xr ? xr.Status + " " + xr.FrameStatus +
        (xr is OpenXrRuntime real ? "\n" + real.PacingStatus + real.DepthStatus : "") : openXrRefusal ?? "OpenXR disabled.";
    private string? openXrRefusal;
    private (int Framebuffer, int Color, int Depth) openXrAlternateDefault;
    private (int Framebuffer, int Color, int Depth) openXrMenuDefault;
    private readonly (int Framebuffer, int Color, int Depth)[] openXrLoadingBackdrops = new (int, int, int)[2];
    private int openXrLoadingBackdropSlot = -1;
    private readonly Dictionary<ulong, int> openXrColorViews = [];
    private readonly Dictionary<ulong, VulkanTexture> openXrDepthImages = [];
    private readonly (int Framebuffer, int Depth)[] openXrEyes = new (int, int)[2];
    private (int Framebuffer, int Color, int Depth) savedEyeRaster;
    private int savedEyeBinding, savedEyeRedirect;
    private int directEye = -1;
    internal bool ComposingOpenXrEye => directEye >= 0;
    internal int SimulatedEyeFramebuffer(int eye) =>
        OpenXr is SimulatedXrRuntime { ShouldRender: true } ? openXrEyes[eye].Framebuffer : 0;
    internal static readonly (byte R, byte G, byte B) OpenXrMarkerRim = (36, 67, 83);
    internal static readonly (byte R, byte G, byte B) OpenXrMarkerCore = (126, 196, 226);
    private bool openXrRightDefaultActive;

    private void PrepareOpenXr(bool headless)
    {
        if (!OpenXrEnabled) return;
        if (OpenXrSimulated)
        {
            OpenXr = SimulatedXrRuntime.Create(OpenXrSimulatedEyeSize, OpenXrSimulatedRightEyeSize);
            return;
        }
        if (headless) return;
        try { OpenXr = OpenXrRuntime.Create(OpenXrHalfRate); }
        catch (Exception error)
        {
            openXrRefusal = "OpenXR unavailable: " + error.Message;
            AddDiagnostic(openXrRefusal);
            throw new InvalidOperationException(openXrRefusal, error);
        }
    }

    private void CreateOpenXrFramebuffers(XrRuntime xr)
    {
        var left = xr.EyeExtent(0);
        bool distinct = xr.EyeExtent(1) != left;
        for (int eye = 0; eye < (distinct ? 2 : 1); eye++)
        {
            var (width, height) = xr.EyeExtent(eye);
            try
            {
                if (eye == 0) CreateDefaultFramebuffer((uint)width, (uint)height);
                else openXrAlternateDefault = AllocateDefaultFramebuffer((uint)width, (uint)height);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Cannot allocate Vulkan output for XR eye {eye} at {width}x{height}.", error);
            }
        }
    }

    internal void SelectOpenXrDefaultFramebuffer(int eye)
    {
        bool right = eye == 1 && openXrAlternateDefault.Framebuffer != 0;
        if (right == openXrRightDefaultActive) return;
        var previous = (_defaultFramebuffer, _defaultColor, _defaultDepth);
        (_defaultFramebuffer, _defaultColor, _defaultDepth) = openXrAlternateDefault;
        openXrAlternateDefault = previous;
        openXrRightDefaultActive = right;
    }

    internal (int Width, int Height) OpenXrMenuExtent { get; private set; }

    internal void BeginOpenXrFrame() => OpenXr?.BeginFrame();

    // Gameplay binds lazily at scene presentation; menus bind before their first draw.
    internal readonly ref struct EyeComposition(VulkanDevice device, int eye, XrRuntime.Projection projection)
    {
        internal void Complete()
        {
            if (device.OpenXr is not { ShouldRender: true } xr || eye != device.directEye ||
                device._defaultFramebuffer != device.openXrEyes[eye].Framebuffer || device._defaultRedirect != 0)
                throw new XrCompositionException("The eye target changed during composition");

            device.EndOpenXrEye();
            xr.CompleteEye(eye, projection);
        }

        public void Dispose()
        {
            if (device.directEye == eye) device.EndOpenXrEye();
        }
    }

    internal EyeComposition ScopeOpenXrEye(int eye, XrRuntime.Projection projection)
    {
        if (ComposingOpenXrEye) throw new XrCompositionException("Already composing an OpenXR eye");
        if (projection == XrRuntime.Projection.Menu) BeginOpenXrEye(eye);
        return new(this, eye, projection);
    }

    internal void BeginOpenXrEye(int eye)
    {
        RequireFrameLifetime();
        if (OpenXr is not { ShouldRender: true } xr || ComposingOpenXrEye)
            throw new XrCompositionException("No ready OpenXR eye");
        Image image = xr.Image(eye);
        xr.Depth.Invalidate(eye);
        var (width, height) = xr.EyeExtent(eye);
        _targets.EndPass(Commands);
        _targets.EndRendering(Commands);
        if (!openXrColorViews.TryGetValue(image.Handle, out int color))
        {
            var usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit;
            if (xr is SimulatedXrRuntime) usage |= ImageUsageFlags.TransferSrcBit | ImageUsageFlags.SampledBit;
            // Match the old encoded-byte blending while the compositor still sees sRGB.
            color = _textures.BorrowColorAttachment(image, (uint)width, (uint)height, xr.TransferFormat, usage);
            openXrColorViews.Add(image.Handle, color);
        }
        ref var target = ref openXrEyes[eye];
        if (target.Framebuffer == 0)
        {
            int depth = _textures.Create((uint)width, (uint)height, Format.D32Sfloat);
            target = (_targets.Create((uint)width, (uint)height), depth);
            _targets.Attach(target.Framebuffer, -1, depth);
        }
        _targets.Attach(target.Framebuffer, 0, color);
        // Discard the old contents, ordering against simulated reuse or an
        // incomplete world pair replaced by the retained loading panel.
        _textures.Get(color)!.Sync.Reset(PipelineStageFlags2.AllCommandsBit);
        savedEyeRaster = (_defaultFramebuffer, _defaultColor, _defaultDepth);
        savedEyeBinding = BoundFramebufferId;
        savedEyeRedirect = _defaultRedirect;
        _defaultRedirect = 0;
        (_defaultFramebuffer, _defaultColor, _defaultDepth) = (target.Framebuffer, color, target.Depth);
        directEye = eye;
    }

    internal void CaptureOpenXrWorldDepth(int sourceId, float near, float far)
    {
        if (!OpenXrHalfRate || directEye < 0 || OpenXr is not { ShouldRender: true } xr) return;
        int eye = directEye;
        xr.Depth.Invalidate(eye);
        if (!(near > 0 && far > near && float.IsFinite(far)) ||
            _textures.Get(sourceId) is not { Format: Format.D32Sfloat, Samples: SampleCountFlags.Count1Bit } source ||
            (source.Usage & ImageUsageFlags.TransferSrcBit) == 0 ||
            !SupportsDepthBlit(source.Format, Format.D32Sfloat)) return;
        uint layer = source.SamplingLayer ?? 0;
        if (layer >= source.Layers || (source.Layers > 1 && layer != eye)) return;

        VulkanTexture destination;
        if (xr is SimulatedXrRuntime) destination = _textures.Get(openXrEyes[eye].Depth)!;
        else
        {
            var image = xr.DepthImage(eye);
            if (image.Handle == 0) return;
            if (!openXrDepthImages.TryGetValue(image.Handle, out var borrowed))
            {
                var (width, height) = xr.EyeExtent(eye);
                // Transfer-only access needs no VkImageView or descriptor.
                borrowed = new VulkanTexture(_context)
                {
                    BorrowedImage = true, Image = image, Width = (uint)width, Height = (uint)height,
                    Format = Format.D32Sfloat, Aspect = ImageAspectFlags.DepthBit, Layers = 1, MipLevels = 1,
                    Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.DepthStencilAttachmentBit
                };
                openXrDepthImages.Add(image.Handle, borrowed);
            }
            destination = borrowed;
            destination.Sync.Reset(PipelineStageFlags2.AllCommandsBit);
        }
        if (source.Image.Handle == destination.Image.Handle) return;
        _targets.EndPass(Commands);
        _targets.FlushAllPendingClears(Commands);
        _targets.EndRendering(Commands);
        _textures.Require(_barriers, Commands, source, ResourceUsage.TransferSrc);
        _textures.Require(_barriers, Commands, destination, ResourceUsage.TransferDst);
        _barriers.Flush(Commands);

        // Match the negative viewport of the final color draw, not the GL raster.
        // The scene shaders already mapped GL clip Z to Vulkan [0,1].
        ImageBlit region = default;
        region.SrcSubresource = new(ImageAspectFlags.DepthBit, 0, layer, 1);
        region.DstSubresource = new(ImageAspectFlags.DepthBit, 0, 0, 1);
        region.SrcOffsets.Element1 = new((int)source.Width, (int)source.Height, 1);
        region.DstOffsets.Element0 = new(0, (int)destination.Height, 0);
        region.DstOffsets.Element1 = new((int)destination.Width, 0, 1);
        _context.Api.CmdBlitImage(Commands, source.Image, ImageLayout.TransferSrcOptimal,
            destination.Image, ImageLayout.TransferDstOptimal, 1, &region, Filter.Nearest);
        _textures.Require(_barriers, Commands, destination, ResourceUsage.DepthWrite);
        _barriers.Flush(Commands);
        xr.Depth.Record(eye, xr.SessionGeneration, near, far);
    }

    private void EndOpenXrEye()
    {
        try
        {
            var color = _textures.Get(_defaultColor)!;
            _targets.EndPass(Commands);
            _targets.EndRendering(Commands);
            _targets.FlushPendingClears(Commands, color);
            _textures.TransitionTexture(Commands, color, ImageLayout.ColorAttachmentOptimal);
        }
        finally
        {
            (_defaultFramebuffer, _defaultColor, _defaultDepth) = savedEyeRaster;
            _defaultRedirect = savedEyeRedirect;
            directEye = -1;
            _targets.Bind(Commands, savedEyeBinding);
        }
    }

    // Keep the eye raster intact when drawing a diagnostic projection or a flat desktop mirror.
    internal void SelectOpenXrCompositionScratch(int? eye)
    {
        _targets.EndPass(Commands);
        int slot = openXrLoadingBackdropSlot;
        if (eye is { } index)
        {
            var xr = OpenXr!;
            var size = xr.EyeExtent(index);
            slot = index == 1 && size != xr.EyeExtent(0) ? 1 : 0;
            // Eye extents are fixed for the runtime. Keep one target per distinct
            // extent instead of retiring and reallocating on every eye switch.
            if (openXrLoadingBackdrops[slot].Framebuffer == 0)
                openXrLoadingBackdrops[slot] = AllocateDefaultFramebuffer((uint)size.Width, (uint)size.Height);
        }
        ref var scratch = ref openXrLoadingBackdrops[slot];
        (_defaultFramebuffer, _defaultColor, _defaultDepth, scratch) =
            (scratch.Framebuffer, scratch.Color, scratch.Depth, (_defaultFramebuffer, _defaultColor, _defaultDepth));
        openXrLoadingBackdropSlot = eye.HasValue ? slot : -1;
    }

    internal void SelectOpenXrMenuFramebuffer((int Width, int Height)? extent)
    {
        _targets.EndPass(Commands);
        if (extent is { } size && size != OpenXrMenuExtent)
        {
            var previous = openXrMenuDefault;
            openXrMenuDefault = AllocateDefaultFramebuffer((uint)size.Width, (uint)size.Height);
            OpenXrMenuExtent = size;
            if (previous.Framebuffer != 0)
            {
                _targets.Delete(previous.Framebuffer);
                ReleaseTexture(previous.Color);
                ReleaseTexture(previous.Depth);
            }
        }
        (_defaultFramebuffer, _defaultColor, _defaultDepth, openXrMenuDefault) =
            (openXrMenuDefault.Framebuffer, openXrMenuDefault.Color, openXrMenuDefault.Depth,
                (_defaultFramebuffer, _defaultColor, _defaultDepth));
    }

}
