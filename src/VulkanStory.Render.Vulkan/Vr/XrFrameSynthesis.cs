using System.Numerics;
using Silk.NET.OpenXR;

namespace VulkanStory.Render.Vulkan.Vr;

// XrFrameSynthesisInfoEXT, XR_EXT_frame_synthesis revision 1, openxr.h.
internal unsafe struct XrFrameSynthesis
{
    internal StructureType Type;
    internal void* Next;
    internal ulong LayerFlags;
    internal SwapchainSubImage Motion;
    internal Vector4 Scale, Offset;
    internal Posef Delta;
    internal SwapchainSubImage Depth;
    internal float MinDepth, MaxDepth, NearZ, FarZ;

    internal static XrFrameSynthesis Create(SwapchainSubImage motion, CompositionLayerDepthInfoKHR depth,
        Posef delta) => new()
    {
        Type = (StructureType)1000211000, Next = null, LayerFlags = 0,
        Motion = motion, Scale = Vector4.One, Offset = default, Delta = delta,
        Depth = depth.SubImage, MinDepth = depth.MinDepth, MaxDepth = depth.MaxDepth,
        NearZ = depth.NearZ, FarZ = depth.FarZ
    };
}
