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
    internal void CopyOpenXrScreenPanel()
    {
        if (OpenXr is not { ShouldRender: true } xr) return;
        if (!xr.SupportsScreenPanel)
        {
            xr.SuppressFrame("OpenXR cylinder layers are unavailable; menu shown on the desktop.");
            return;
        }
        var source = DefaultColorTexture()!;
        var (eyeWidth, eyeHeight) = xr.EyeExtent(0);
        int width = (int)source.Width, height = (int)source.Height;
        var fit = BlitPresentPath.Fit(width, height, Math.Min(width, eyeWidth), Math.Min(height, eyeHeight));
        CopyOpenXrEye(0, (fit.Width, fit.Height));
        xr.MarkScreenPanelCopied(fit.Width, fit.Height);
    }

    internal void CopyOpenXrEye(int eye, (int Width, int Height)? panelExtent = null)
    {
        if (OpenXr is not { ShouldRender: true } xr) return;
        RequireFrameLifetime();
        using GpuSection gpuSection = BeginGpuSection("xr_eye_copy");
        var (width, height) = xr.EyeExtent(eye);
        var source = DefaultColorTexture() ?? throw new InvalidOperationException("The eye frame has no finished colour image.");
        if (panelExtent is { } panel)
            (width, height) = panel;
        else if (source.Width != (uint)width || source.Height != (uint)height)
            throw new InvalidOperationException($"XR eye {eye} output is {source.Width}x{source.Height}; expected {width}x{height}.");
        CommandBuffer commands = Commands;
        _targets.FlushAllPendingClears(commands);
        _targets.EndPass(commands);
        _targets.EndRendering(commands);
        var transfer = _textures.Get(openXrTransfers[eye]) ?? throw new InvalidOperationException("The eye transfer texture was lost.");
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
        _textures.TransitionTexture(commands, transfer, ImageLayout.TransferSrcOptimal);
        Image destination = xr.Image(eye);
        // Simulated images are reused across in-flight frames. Real XR acquire/wait
        // owns that ordering; the simulated copies need a dependency on earlier writes.
        bool simulated = xr is SimulatedXrRuntime;
        var barrier = new ImageMemoryBarrier2 { SType = StructureType.ImageMemoryBarrier2,
            SrcStageMask = simulated ? PipelineStageFlags2.AllCommandsBit : PipelineStageFlags2.None,
            SrcAccessMask = simulated ? AccessFlags2.MemoryWriteBit : AccessFlags2.None,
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
        xr.MarkCopied(eye);
    }
}
