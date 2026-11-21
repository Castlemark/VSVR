using System.Numerics;
using VulkanStory.Render.Vulkan.Core;
using V = Silk.NET.Vulkan;

namespace VulkanStory.Render.Vulkan.Vr;

internal abstract unsafe class XrRuntime : IDisposable
{
    internal Quaternion LocalToAnchorRotation { get; private protected set; } = Quaternion.Identity;
    internal bool Running { get; private protected set; }
    internal bool ShouldRender { get; private protected set; }
    internal abstract (int Width, int Height) EyeExtent(int eye);
    internal V.Format ColorFormat { get; private protected set; }
    internal V.Format TransferFormat => ColorFormat == V.Format.B8G8R8A8Srgb ? V.Format.B8G8R8A8Unorm : V.Format.R8G8B8A8Unorm;
    internal float? FrameDeltaSeconds { get; private protected set; }
    internal string Status { get; private protected set; } = "OpenXR is starting.";
    internal string RuntimeName { get; private protected set; } = "";
    internal string FrameStatus { get; private protected set; } = "Waiting for session readiness.";

    internal virtual V.Result CreateVulkanInstance(V.Vk vk, V.InstanceCreateInfo* createInfo, out V.Instance created) =>
        vk.CreateInstance(createInfo, null, out created);

    // Null leaves adapter enumeration, preference and usability checks to the context.
    internal virtual V.PhysicalDevice? SelectPhysicalDevice(V.Instance vkInstance) => null;

    internal virtual V.Result CreateVulkanDevice(V.Vk vk, V.PhysicalDevice physical, V.DeviceCreateInfo* createInfo, out V.Device created) =>
        vk.CreateDevice(physical, createInfo, null, out created);

    internal abstract void Attach(VulkanContext device);

    protected static void ValidateEyeExtent(VulkanContext device, int eye, uint width, uint height,
        uint maxWidth = uint.MaxValue, uint maxHeight = uint.MaxValue)
    {
        device.Api.GetPhysicalDeviceProperties(device.PhysicalDevice, out V.PhysicalDeviceProperties properties);
        var limits = properties.Limits;
        maxWidth = Math.Min(maxWidth, Math.Min(limits.MaxImageDimension2D,
            Math.Min(limits.MaxFramebufferWidth, limits.MaxViewportDimensions[0])));
        maxHeight = Math.Min(maxHeight, Math.Min(limits.MaxImageDimension2D,
            Math.Min(limits.MaxFramebufferHeight, limits.MaxViewportDimensions[1])));
        // The stock post chain includes quarter-resolution attachments.
        if (width < 4 || height < 4 || width > maxWidth || height > maxHeight ||
            width > int.MaxValue || height > int.MaxValue)
            throw new NotSupportedException($"XR eye {eye} recommended extent {width}x{height} is unsupported " +
                $"(minimum 4x4; runtime/device maximum {maxWidth}x{maxHeight}).");
    }

    internal abstract void PollEvents();
    internal abstract void BeginFrame();
    internal abstract OpenXrEyeView Eye(int eye);
    internal abstract V.Image Image(int eye);
    internal abstract void MarkCopied(int eye);
    internal abstract void SuppressFrame(string? reason = null);
    internal abstract void EndFrame();
    public abstract void Dispose();
}
