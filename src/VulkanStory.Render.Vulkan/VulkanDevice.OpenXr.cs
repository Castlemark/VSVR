using System.Numerics;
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
    internal bool OpenXrDesktopMirrorBypassedThisFrame { get; private set; }
    internal string OpenXrStatus => OpenXr is { } xr ? xr.Status + " " + xr.FrameStatus : openXrRefusal ?? "OpenXR disabled.";
    private string? openXrRefusal;
    private readonly int[] openXrTransfers = new int[2];
    private (int Framebuffer, int Color, int Depth) openXrAlternateDefault;
    private (int Framebuffer, int Color, int Depth) openXrMenuDefault;
    private readonly (int Framebuffer, int Color, int Depth)[] openXrLoadingBackdrops = new (int, int, int)[2];
    private int openXrLoadingBackdropSlot = -1;
    private int openXrCopiedSlots;
    private int openXrPanelMarkerTexture;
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
        try { OpenXr = OpenXrRuntime.Create(OpenXrFoveationEnabled); }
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

    // The world may already have updated the desktop raster. Use separate
    // scratch storage when replacing an incomplete world pair with the backdrop.
    internal void SelectOpenXrLoadingBackdrop(int? eye)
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

    // Capture the finished eye before another draw. XR owns the destination;
    // the renderer owns the raster and transfer images.
    internal bool CopyOpenXrScreenPanel(Vector2? marker = null)
    {
        if (OpenXr is not { ShouldRender: true } xr) return false;
        if (!xr.SupportsScreenPanel)
        {
            xr.SuppressFrame("OpenXR cylinder layers are unavailable; menu shown on the desktop.");
            return false;
        }
        int slot = xr.AcquireScreenPanelImage();
        if (slot < 0) return false;
        var source = DefaultColorTexture()!;
        var (eyeWidth, eyeHeight) = xr.EyeExtent(0);
        int width = (int)source.Width, height = (int)source.Height;
        var fit = BlitPresentPath.Fit(width, height, Math.Min(width, eyeWidth), Math.Min(height, eyeHeight));
        if (marker.HasValue && openXrPanelMarkerTexture == 0)
        {
            var (r, g, b) = OpenXrMarkerRim;
            var (cr, cg, cb) = OpenXrMarkerCore;
            byte* rgba = stackalloc byte[] { r, g, b, 255, cr, cg, cb, 255 };
            openXrPanelMarkerTexture = CreateTexture2DRaw(2, 1, 0x1908, (nint)rgba, 8, false);
        }
        CopyOpenXrImage(xr, source, openXrTransfers[0], slot, fit.Width, fit.Height, marker);
        xr.MarkScreenPanelCopied(fit.Width, fit.Height, width / (float)height);
        return true;
    }

    internal void CopyOpenXrEye(int eye)
    {
        if (OpenXr is not { ShouldRender: true } xr) return;
        var (width, height) = xr.EyeExtent(eye);
        var source = DefaultColorTexture() ?? throw new InvalidOperationException("The eye frame has no finished colour image.");
        if (source.Width != (uint)width || source.Height != (uint)height)
            throw new InvalidOperationException($"XR eye {eye} output is {source.Width}x{source.Height}; expected {width}x{height}.");
        CopyOpenXrImage(xr, source, openXrTransfers[eye], eye, width, height);
        xr.MarkCopied(eye);
    }

    private void CopyOpenXrImage(XrRuntime xr, VulkanTexture source, int transferId, int slot, int width, int height,
        Vector2? marker = null)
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
        bool scaled = width != (int)source.Width || height != (int)source.Height;
        _context.Api.CmdBlitImage(commands, source.Image, ImageLayout.TransferSrcOptimal,
            transfer.Image, ImageLayout.TransferDstOptimal, 1, &blit, scaled ? Filter.Linear : Filter.Nearest);
        if (marker is { } uv) BlitOpenXrPanelMarker(commands, transfer, width, height, xr.MenuHeadPosition(), uv);
        _textures.TransitionTexture(commands, transfer, ImageLayout.TransferSrcOptimal);
        Image destination = xr.Image(slot);
        // Simulated images are reused across in-flight frames. Real XR acquire/wait
        // owns ordering across frames, not when the retained front end replaces
        // a partial world pair (including a cylinder using eye slot zero).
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

    private void BlitOpenXrPanelMarker(CommandBuffer commands, VulkanTexture transfer, int width, int height,
        Vector3 head, Vector2 uv)
    {
        var marker = _textures.Get(openXrPanelMarkerTexture)!;
        _textures.TransitionTexture(commands, marker, ImageLayout.TransferSrcOptimal);
        var orderBlits = new MemoryBarrier2 { SType = StructureType.MemoryBarrier2,
            SrcStageMask = PipelineStageFlags2.TransferBit, SrcAccessMask = AccessFlags2.TransferWriteBit,
            DstStageMask = PipelineStageFlags2.TransferBit, DstAccessMask = AccessFlags2.TransferWriteBit };
        var dependency = new DependencyInfo { SType = StructureType.DependencyInfo,
            MemoryBarrierCount = 1, PMemoryBarriers = &orderBlits };
        _context.Api.CmdPipelineBarrier2(commands, &dependency);

        int x = Math.Clamp((int)(uv.X * width), 0, width - 1);
        int y = Math.Clamp((int)(uv.Y * height), 0, height - 1);
        float angle = (uv.X - .5f) * XrRuntime.MenuPanelArcWidth / XrRuntime.MenuPanelRadius;
        var hit = new Vector3(MathF.Sin(angle) * XrRuntime.MenuPanelRadius,
            (.5f - uv.Y) * XrRuntime.MenuPanelArcWidth * height / width,
            -MathF.Cos(angle) * XrRuntime.MenuPanelRadius);
        const int maxRadius = 24;
        int radius = Math.Clamp((int)MathF.Round(Vector3.Distance(head, hit) *
            XrRuntime.MenuMarkerAngularRadiusTangent * width / XrRuntime.MenuPanelArcWidth), 1, maxRadius);
        float innerRadius = radius * .7f;
        ImageBlit* regions = stackalloc ImageBlit[(2 * maxRadius + 1) * 3];
        uint count = 0;
        var blit = new ImageBlit {
            SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1) };
        for (int dy = Math.Max(-radius, -y); dy <= Math.Min(radius, height - 1 - y); dy++)
        {
            int outer = (int)MathF.Sqrt(radius * radius - dy * dy);
            float innerRemaining = innerRadius * innerRadius - dy * dy;
            int inner = innerRemaining < 0 ? -1 : (int)MathF.Sqrt(innerRemaining);
            int coreLeft = inner < 0 ? x + outer + 1 : x - inner;
            int coreRight = inner < 0 ? coreLeft : x + inner + 1;
            for (int segment = 0; segment < 3; segment++)
            {
                int left = Math.Max(0, segment == 0 ? x - outer : segment == 1 ? coreLeft : coreRight);
                int right = Math.Min(width, segment == 0 ? coreLeft : segment == 1 ? coreRight : x + outer + 1);
                if (left >= right) continue;
                int color = segment == 1 ? 1 : 0;
                blit.SrcOffsets.Element0 = new Offset3D(color, 0, 0);
                blit.SrcOffsets.Element1 = new Offset3D(color + 1, 1, 1);
                blit.DstOffsets.Element0 = new Offset3D(left, y + dy, 0);
                blit.DstOffsets.Element1 = new Offset3D(right, y + dy + 1, 1);
                regions[count++] = blit;
            }
        }
        _context.Api.CmdBlitImage(commands, marker.Image, ImageLayout.TransferSrcOptimal,
            transfer.Image, ImageLayout.TransferDstOptimal, count, regions, Filter.Nearest);
    }
}
