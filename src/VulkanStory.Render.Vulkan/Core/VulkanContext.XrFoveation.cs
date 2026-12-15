using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace VulkanStory.Render.Vulkan.Core;

internal sealed unsafe partial class VulkanContext
{
    private const string ShadingRateExtension = "VK_KHR_fragment_shading_rate";
    internal Extent2D XrShadingRateTile { get; private set; }
    internal bool XrLayeredRates { get; private set; }

    private bool QueryXrShadingRate()
    {
        var ratesFeature = new PhysicalDeviceFragmentShadingRateFeaturesKHR
        {
            SType = StructureType.PhysicalDeviceFragmentShadingRateFeaturesKhr,
        };
        var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &ratesFeature };
        Api.GetPhysicalDeviceFeatures2(PhysicalDevice, &features);
        if (!ratesFeature.AttachmentFragmentShadingRate) return false;

        var properties = new PhysicalDeviceFragmentShadingRatePropertiesKHR
        {
            SType = StructureType.PhysicalDeviceFragmentShadingRatePropertiesKhr,
        };
        var properties2 = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &properties };
        Api.GetPhysicalDeviceProperties2(PhysicalDevice, &properties2);
        var min = properties.MinFragmentShadingRateAttachmentTexelSize;
        var max = properties.MaxFragmentShadingRateAttachmentTexelSize;
        if (min.Width > 16 || min.Height > 16 || max.Width < 16 || max.Height < 16) return false;

        if (Api.GetPhysicalDeviceImageFormatProperties(PhysicalDevice, Format.R8Uint, ImageType.Type2D,
                ImageTiling.Optimal, ImageUsageFlags.TransferDstBit | ImageUsageFlags.FragmentShadingRateAttachmentBitKhr,
                0, out var imageProperties) != Result.Success) return false;

        var address = (nint)Api.GetInstanceProcAddr(Instance, "vkGetPhysicalDeviceFragmentShadingRatesKHR").Handle;
        if (address == 0) return false;
        var query = (delegate* unmanaged<PhysicalDevice, uint*, PhysicalDeviceFragmentShadingRateKHR*, Result>)address;
        uint count = 0;
        if (query(PhysicalDevice, &count, null) != Result.Success || count == 0) return false;
        var rates = new PhysicalDeviceFragmentShadingRateKHR[count];
        for (int i = 0; i < rates.Length; i++) rates[i].SType = StructureType.PhysicalDeviceFragmentShadingRateKhr;
        fixed (PhysicalDeviceFragmentShadingRateKHR* first = rates)
            if (query(PhysicalDevice, &count, first) != Result.Success) return false;

        int supported = 0;
        for (int i = 0; i < count; i++)
        {
            var rate = rates[i];
            if ((rate.SampleCounts & SampleCountFlags.Count1Bit) == 0) continue;
            int width = rate.FragmentSize.Width switch { 1 => 0, 2 => 4, 4 => 8, _ => -16 };
            int height = rate.FragmentSize.Height switch { 1 => 0, 2 => 1, 4 => 2, _ => -16 };
            if (width >= 0 && height >= 0) supported |= 1 << (width | height);
        }
        const int required = (1 << 0) | (1 << 1) | (1 << 4) | (1 << 5) | (1 << 6) | (1 << 9) | (1 << 10);
        if ((supported & required) != required) return false;
        XrLayeredRates = properties.LayeredShadingRateAttachments && imageProperties.MaxArrayLayers >= 2;
        XrShadingRateTile = new Extent2D(16, 16);
        return true;
    }
}
