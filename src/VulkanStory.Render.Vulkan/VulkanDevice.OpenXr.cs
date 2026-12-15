using Silk.NET.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    internal bool OpenXrEnabled { get; set; }
    internal bool OpenXrFoveationEnabled { get; set; }
    internal bool OpenXrSimulated { get; set; }
    internal (int Width, int Height) OpenXrSimulatedEyeSize { get; set; }
    internal (int Width, int Height) OpenXrSimulatedRightEyeSize { get; set; }
    internal XrRuntime? OpenXr { get; private set; }
    internal bool SuppressOpenXrDesktopMirror => OpenXr is OpenXrRuntime { Running: true };
    internal bool OpenXrDesktopMirrorBypassedThisFrame { get; private set; }
    internal string OpenXrStatus => OpenXr is { } xr ? xr.Status + " " + xr.FrameStatus : openXrRefusal ?? "OpenXR disabled.";
    private string? openXrRefusal;
    private readonly int[] openXrTransfers = new int[2];
    private (int Framebuffer, int Color, int Depth) openXrAlternateDefault;
    private (int Framebuffer, int Color, int Depth) openXrMenuDefault;
    private readonly (int Framebuffer, int Color, int Depth)[] openXrLoadingBackdrops = new (int, int, int)[2];
    private int openXrLoadingBackdropSlot = -1;
    private int openXrCopiedSlots;
    private readonly Dictionary<ulong, int> openXrColorViews = [];
    private readonly (int Framebuffer, int Depth)[] openXrMenuEyes = new (int, int)[2];
    private (int Framebuffer, int Color, int Depth) savedMenuRaster;
    private int savedMenuBinding, savedMenuRedirect;
    private int directMenuEye = -1;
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
        try { OpenXr = OpenXrRuntime.Create(); }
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
                openXrTransfers[eye] = _textures.Create((uint)width, (uint)height, xr.TransferFormat);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Cannot allocate Vulkan output for XR eye {eye} at {width}x{height}.", error);
            }
        }
        if (!distinct) openXrTransfers[1] = openXrTransfers[0];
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

    internal void BeginOpenXrFrame()
    {
        openXrCopiedSlots = 0;
        OpenXr?.BeginFrame();
    }

    internal void BeginOpenXrMenuEye(int eye)
    {
        RequireFrameLifetime();
        if (OpenXr is not { ShouldRender: true } xr || directMenuEye != -1)
            throw new XrCompositionException("No ready OpenXR menu eye");
        Image image = xr.Image(eye);
        var (width, height) = xr.EyeExtent(eye);
        _targets.EndPass(Commands);
        _targets.EndRendering(Commands);
        if (!openXrColorViews.TryGetValue(image.Handle, out int color))
        {
            var usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit;
            if (xr is SimulatedXrRuntime) usage |= ImageUsageFlags.TransferSrcBit;
            // Match the old encoded-byte blending while the compositor still sees sRGB.
            color = _textures.BorrowColorAttachment(image, (uint)width, (uint)height, xr.TransferFormat, usage);
            openXrColorViews.Add(image.Handle, color);
        }
        ref var target = ref openXrMenuEyes[eye];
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
        savedMenuRaster = (_defaultFramebuffer, _defaultColor, _defaultDepth);
        savedMenuBinding = BoundFramebufferId;
        savedMenuRedirect = _defaultRedirect;
        _defaultRedirect = 0;
        (_defaultFramebuffer, _defaultColor, _defaultDepth) = (target.Framebuffer, color, target.Depth);
        directMenuEye = eye;
    }

    internal void EndOpenXrMenuEye()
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
            (_defaultFramebuffer, _defaultColor, _defaultDepth) = savedMenuRaster;
            _defaultRedirect = savedMenuRedirect;
            directMenuEye = -1;
            _targets.Bind(Commands, savedMenuBinding);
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

    internal void FinishOpenXrEye(int eye)
    {
        if (OpenXr is not { ShouldRender: true } xr) return;
        if (directMenuEye >= 0)
        {
            if (eye != directMenuEye || _defaultFramebuffer != openXrMenuEyes[eye].Framebuffer)
                throw new XrCompositionException("The menu eye target changed during composition");
            xr.MarkCopied(eye);
            return;
        }
        var (width, height) = xr.EyeExtent(eye);
        var source = DefaultColorTexture() ?? throw new XrCompositionException("The eye frame has no finished colour image");
        if (source.Width != (uint)width || source.Height != (uint)height)
            throw new XrCompositionException($"Eye output is {source.Width}x{source.Height}; expected {width}x{height}");
        CopyOpenXrImage(xr, source, openXrTransfers[eye], eye, width, height);
        xr.MarkCopied(eye);
    }

    private void CopyOpenXrImage(XrRuntime xr, VulkanTexture source, int transferId, int slot, int width, int height)
    {
        RequireFrameLifetime();
        using GpuSection gpuSection = BeginGpuSection("xr_image_copy");
        CommandBuffer commands = Commands;
        _targets.FlushPendingClears(commands, source);
        _targets.EndPass(commands);
        _targets.EndRendering(commands);
        var transfer = _textures.Get(transferId) ?? throw new InvalidOperationException("The XR transfer texture was lost.");
        _textures.TransitionTexture(commands, source, ImageLayout.TransferSrcOptimal);
        _textures.TransitionTexture(commands, transfer, ImageLayout.TransferDstOptimal);
        var blit = new ImageBlit {
            SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1) };
        // Match the desktop presentation's GL-to-Vulkan vertical orientation.
        blit.SrcOffsets.Element0 = new Offset3D(0, (int)source.Height, 0);
        blit.SrcOffsets.Element1 = new Offset3D((int)source.Width, 0, 1);
        blit.DstOffsets.Element0 = new Offset3D(0, 0, 0);
        blit.DstOffsets.Element1 = new Offset3D(width, height, 1);
        _context.Api.CmdBlitImage(commands, source.Image, ImageLayout.TransferSrcOptimal,
            transfer.Image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Nearest);
        _textures.TransitionTexture(commands, transfer, ImageLayout.TransferSrcOptimal);
        Image destination = xr.Image(slot);
        // Simulated images are reused across in-flight frames. Real XR acquire/wait
        // owns ordering across frames, not when the retained front end replaces
        // a partial world pair.
        bool orderEarlierWrites = (openXrCopiedSlots & (1 << slot)) != 0 || xr is SimulatedXrRuntime;
        var barrier = new ImageMemoryBarrier2 { SType = StructureType.ImageMemoryBarrier2,
            SrcStageMask = orderEarlierWrites ? PipelineStageFlags2.AllCommandsBit : PipelineStageFlags2.None,
            SrcAccessMask = orderEarlierWrites ? AccessFlags2.MemoryWriteBit : AccessFlags2.None,
            DstStageMask = PipelineStageFlags2.TransferBit, DstAccessMask = AccessFlags2.TransferWriteBit,
            OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.TransferDstOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = destination, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
        var dependency = new DependencyInfo { SType = StructureType.DependencyInfo,
            ImageMemoryBarrierCount = 1, PImageMemoryBarriers = &barrier };
        _context.Api.CmdPipelineBarrier2(commands, &dependency);
        var copy = new ImageCopy {
            SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            Extent = new Extent3D((uint)width, (uint)height, 1) };
        // The blit also handles RGBA/BGRA channel order. A matching UNORM -> sRGB
        // raw copy then preserves gamma-encoded bytes without a second gamma encode.
        // TODO(VR-01): write final composition directly to non-owning XR image views,
        // preserving this colour/Y contract while removing the flip/transfer image.
        _context.Api.CmdCopyImage(commands, transfer.Image, ImageLayout.TransferSrcOptimal,
            destination, ImageLayout.TransferDstOptimal, 1, &copy);
        barrier.SrcStageMask = PipelineStageFlags2.TransferBit;
        barrier.SrcAccessMask = AccessFlags2.TransferWriteBit;
        barrier.DstStageMask = PipelineStageFlags2.ColorAttachmentOutputBit;
        barrier.DstAccessMask = AccessFlags2.ColorAttachmentReadBit | AccessFlags2.ColorAttachmentWriteBit;
        barrier.OldLayout = ImageLayout.TransferDstOptimal;
        barrier.NewLayout = ImageLayout.ColorAttachmentOptimal;
        _context.Api.CmdPipelineBarrier2(commands, &dependency);
        openXrCopiedSlots |= 1 << slot;
    }

}
