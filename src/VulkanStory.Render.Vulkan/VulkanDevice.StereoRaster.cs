using Silk.NET.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private VulkanFramebuffer? splitPrimary, splitLiquid;
    private VulkanFramebuffer? splitLeft, splitLeftLiquid;
    private long eyeExtractCopies, eyeExtractBytes;

    internal void SelectSplitRaster(int left, int right, int waterLeft, int waterRight)
    {
        splitLeft = _targets.Get(left) ?? throw new InvalidOperationException("Missing left raster");
        splitPrimary = _targets.Get(right) ?? throw new InvalidOperationException("Missing right raster");
        splitLeftLiquid = _targets.Get(waterLeft) ?? throw new InvalidOperationException("Missing left liquid depth");
        splitLiquid = _targets.Get(waterRight) ?? throw new InvalidOperationException("Missing right liquid depth");
        AcquireStereoTarget(primaryViews, left, uint.MaxValue);
    }

    private (uint Width, uint Height) StereoExtent(VulkanFramebuffer scene)
    {
        var right = scene == splitLeft ? splitPrimary : scene == splitLeftLiquid ? splitLiquid : null;
        return right == null ? (scene.Width, scene.Height)
            : (Math.Max(scene.Width, right.Width), Math.Max(scene.Height, right.Height));
    }

    private void BindStereoRaster(NativePipeline pipeline)
    {
        var left = splitLeft ?? primaryViews.Source!;
        var right = splitPrimary ?? left;
        WriteNative(pipeline, pipeline.Uniform("stereoRaster"), left.Width, left.Height, right.Width, right.Height);
    }

    // Copy the active rectangle, never the padding or a filtered depth sample.
    internal void ExtractStereoEye(int source, int destination, int eye, bool depthOnly = false)
    {
        var src = _targets.Get(source) ?? throw new InvalidOperationException("Missing stereo raster");
        var dst = _targets.Get(destination) ?? throw new InvalidOperationException("Missing eye target");
        using var section = BeginGpuSection("xr_eye_extract");
        var cmd = Commands;
        _targets.FlushAllPendingClears(cmd);
        _targets.EndRendering(cmd);
        int colors = depthOnly ? 0 : dst.Color.Length;
        for (int i = -1; i < colors; i++)
        {
            int id = i < 0 ? dst.DepthTextureId : dst.Color[i].TextureId;
            if (id == 0) continue;
            var from = _textures.Get(i < 0 ? src.DepthTextureId : src.Color[i].TextureId);
            var to = _textures.Get(id);
            if (from == null || to == null || from.Format != to.Format || from.Width < to.Width ||
                from.Height < to.Height || (uint)eye >= from.Layers || from == to)
                throw new InvalidOperationException("Incompatible multiview eye extraction");
            _textures.Require(_barriers, cmd, from, ResourceUsage.TransferSrc);
            _textures.Require(_barriers, cmd, to, ResourceUsage.TransferDst);
            _barriers.Flush(cmd);
            var copy = new ImageCopy
            {
                SrcSubresource = new(from.Aspect, 0, (uint)eye, 1),
                DstSubresource = new(to.Aspect, 0, to.SamplingLayer ?? 0, 1),
                Extent = new(to.Width, to.Height, 1)
            };
            _context.Api.CmdCopyImage(cmd, from.Image, ImageLayout.TransferSrcOptimal,
                to.Image, ImageLayout.TransferDstOptimal, 1, &copy);
            if (Vr.XrRuntime.ProfileTimedRun)
            {
                eyeExtractCopies++;
                eyeExtractBytes += (long)to.Width * to.Height * BytesPerPixel(to.Format);
            }
        }
    }

    internal void PublishSplitPrimary(int eye)
    {
        if (splitPrimary != null)
            ExtractStereoEye(primaryBoth, eye == 0 ? splitLeft!.Id : splitPrimary.Id, eye);
    }

    internal void ClearSplitPrimary(int motion)
    {
        if (splitPrimary != null) ClearSplitLayers(primaryViews, motion);
    }

    private void ClearSplitLayers(StereoLayer layer, int motion)
    {
        // Even an empty pool must publish far depth. A rendering loadOp
        // cannot do that if no draw opens the rendering scope.
        var cmd = Commands;
        _targets.EndRendering(cmd);
        layer.Both!.ClearViews = false;
        for (int i = 0; i < layer.OwnedImages.Length; i++)
        {
            var texture = _textures.Get(layer.OwnedImages[i])!;
            _textures.Require(_barriers, cmd, texture, ResourceUsage.TransferDst);
            _barriers.Flush(cmd);
            var range = new ImageSubresourceRange(texture.Aspect, 0, 1, 0, 2);
            if (texture.Aspect == ImageAspectFlags.DepthBit)
            {
                var far = new ClearDepthStencilValue(1, 0);
                _context.Api.CmdClearDepthStencilImage(cmd, texture.Image, ImageLayout.TransferDstOptimal, &far, 1, &range);
            }
            else
            {
                var clear = new ClearColorValue(0f, 0f, 0f, i == motion ? 0f : 1f);
                _context.Api.CmdClearColorImage(cmd, texture.Image, ImageLayout.TransferDstOptimal, &clear, 1, &range);
            }
        }
    }

    internal void PublishSplitLiquid()
    {
        if (splitLiquid == null) return;
        ExtractStereoEye(liquidViews.Target, liquidSource, 0);
        ExtractStereoEye(liquidViews.Target, splitLiquid.Id, 1);
    }
}
