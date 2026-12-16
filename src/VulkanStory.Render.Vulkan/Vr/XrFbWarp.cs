using Silk.NET.OpenXR;

namespace VulkanStory.Render.Vulkan.Vr;

// The address of this value is chained directly after the eye's KHR depth.
internal unsafe struct XrFbWarp
{
    internal CompositionLayerSpaceWarpInfoFB Info;

    internal static XrFbWarp Create(SwapchainSubImage motion, CompositionLayerDepthInfoKHR depth, Posef delta) =>
        new()
        {
            Info = new CompositionLayerSpaceWarpInfoFB
            {
                Type = StructureType.CompositionLayerSpaceWarpInfoFB,
                MotionVectorSubImage = motion,
                AppSpaceDeltaPose = delta,
                DepthSubImage = depth.SubImage,
                MinDepth = depth.MinDepth,
                MaxDepth = depth.MaxDepth,
                NearZ = depth.NearZ,
                FarZ = depth.FarZ
            }
        };
}
