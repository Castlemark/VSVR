using Silk.NET.OpenXR;

namespace VulkanStory.Render.Vulkan.Vr;

internal static class XrSlot
{
    internal const int Count = 6;
    internal static int Color(int eye) => eye;
    internal static int Depth(int eye) => 2 + eye;
    internal static int Motion(int eye) => 4 + eye;
    internal static bool IsMotion(int slot) => slot >= Motion(0);
    internal static bool IsDepth(int slot) => slot >= Depth(0) && !IsMotion(slot);
    internal static int Eye(int slot) => slot & 1;
    internal static bool HoldsColor(bool[] held) => held[Color(0)] || held[Color(1)];
    internal static bool HoldsMotion(bool[] held) => held[Motion(0)] || held[Motion(1)];
}

internal enum ReprojectionPath { ColorOnly, Depth, DepthAndMovement, FrameSynthesis, SpaceWarp }

internal readonly record struct XrReprojection(bool Khr, bool Valve, bool Ext, bool Fb)
{
    internal bool Vectors => Ext || Fb;
    internal bool NeedsDepth => Khr || Vectors;

    // Instance creation only. Retry independent extensions without a rejected companion.
    internal IEnumerable<XrReprojection> Candidates()
    {
        foreach (var basis in Bases())
        {
            yield return basis;
            if (Ext && Fb)
            {
                yield return basis with { Fb = false };
                yield return basis with { Ext = false };
            }
            if (Vectors) yield return basis with { Ext = false, Fb = false };
        }
    }

    private IEnumerable<XrReprojection> Bases()
    {
        if (Khr && Valve) yield return this;
        if (Khr) yield return this with { Valve = false };
        yield return this with { Khr = false, Valve = false };
    }
}

internal readonly record struct XrProjection(uint Generation, bool Visible, Space Space, long DisplayTime,
    View[] Views, (int Width, int Height)[] Sizes, Swapchain[] Chains);
