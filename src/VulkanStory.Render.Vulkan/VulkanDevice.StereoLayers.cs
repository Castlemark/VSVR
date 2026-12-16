using Silk.NET.Vulkan;
using VulkanStory.Render.Vulkan.Core;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private int CreateStereoImage(uint width, uint height, Format format, bool eyeLocal = false)
    {
        int id = _textures.Create(width, height, format, layers: 2);
        if (eyeLocal) _textures.Get(id)!.SamplingLayer = 0;
        return id;
    }

    private void InvalidateStereoAttachment(int id)
    {
        if (id == 0) return;
        if (primaryViews.Both is { } both &&
            (both.DepthTextureId == id || Array.Exists(both.Color, slot => slot.TextureId == id)))
            ReleasePrimaryViews();
        if (liquidViews.Both?.DepthTextureId == id)
        {
            ResetLiquidPair();
            ReleaseStereoLayer(liquidViews);
        }
    }

    // Primary and liquid borrow attachments. Only intermediate draws (including
    // mod solids) allocate images here. OpenXR swapchain images never enter this list.
    private sealed class StereoLayer
    {
        internal VulkanFramebuffer? Source, Both, Right;
        internal int Target => Both?.Id ?? 0;
        internal int[] OwnedImages = [];
        internal RenderTargetFormats? Formats;
    }

    private bool EnsureStereoLayer(StereoLayer layer, VulkanFramebuffer scene,
        RenderTargetFormats? formats = null, bool primary = false)
    {
        var (width, height) = StereoExtent(scene);
        // Framebuffer IDs are recycled; compare the objects, not just handles.
        if (layer.Source == scene && layer.Both is { } both && _targets.Get(both.Id) == both &&
            both.Width == width && both.Height == height && Equals(formats, layer.Formats) &&
            (primary || both.XrEyeSpace.HasValue == scene.XrEyeSpace.HasValue) &&
            (!primary || layer.Right is { } right && _targets.Get(right.Id) == right)) return false;

        ReleaseStereoLayer(layer);
        try
        {
            layer.Source = scene;
            layer.Formats = formats;
            layer.Both = _targets.Get(_targets.Create(width, height))!;
            layer.Both.ViewMask = 3;
            if (primary || scene.XrEyeSpace.HasValue) MarkXrEyeSpaceTarget(layer.Target, "Multiview");
            if (primary)
            {
                layer.Right = _targets.Get(_targets.Create(scene.Width, scene.Height))!;
                MarkXrEyeSpaceTarget(layer.Right.Id, "Primary");
            }
            return true;
        }
        catch { ReleaseStereoLayer(layer); throw; }
    }

    private void ReleaseStereoLayer(StereoLayer layer)
    {
        var both = layer.Both;
        var right = layer.Right;
        var images = layer.OwnedImages;
        layer.Source = layer.Both = layer.Right = null;
        layer.OwnedImages = [];
        layer.Formats = null;
        if (both != null && _targets.Get(both.Id) == both) DeleteFramebuffer(both.Id);
        if (right != null && _targets.Get(right.Id) == right) DeleteFramebuffer(right.Id);
        foreach (int image in images) if (image != 0) DeleteTexture(image);
    }
}
