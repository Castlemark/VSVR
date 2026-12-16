using Silk.NET.OpenXR;

namespace VulkanStory.Render.Vulkan.Vr;

// Valve v1 ABI (not in Khronos headers):
// https://partner.steamgames.com/doc/steamhardware/steamframe/reprojection#XR_VALVE_app_space_delta_pose
internal unsafe struct ValveDeltaInfo
{
    internal StructureType Type;
    internal void* Next;
    internal ulong Flags;
    internal Space AppSpace;
    internal long DisplayTime;
    internal Posef Delta;
    internal float NearZ, FarZ;
}

internal unsafe delegate Result SetValveDelta(Session session, ValveDeltaInfo* info);

internal sealed unsafe class XrDepthFrame
{
    internal delegate Result End(FrameEndInfo* frame);
    private readonly (uint Generation, float Near, float Far)[] planes = new (uint, float, float)[2];

    internal void Record(int eye, uint generation, float near, float far) =>
        planes[eye] = (generation, near, far);

    internal XrAppMovement Movement { get; } = new();
    private uint lastGeneration;
    private Space lastSpace;
    private bool reportedValveFailure;
    internal Result? ValveResult { get; private set; }
    internal void Clear()
    {
        Movement.Clear();
        Array.Clear(planes);
    }
    internal void Invalidate(int eye) => planes[eye] = default;
    internal bool Valid(int eye, uint generation)
    {
        var (session, near, far) = planes[eye];
        return session == generation && near > 0 && far > near && float.IsFinite(far);
    }

    internal bool CanSubmit(int eye, uint generation, View view, Swapchain chain)
    {
        var fov = view.Fov;
        return Valid(eye, generation) && chain.Handle != 0 &&
            fov.AngleLeft > -MathF.PI / 2 && fov.AngleLeft < fov.AngleRight && fov.AngleRight < MathF.PI / 2 &&
            fov.AngleDown > -MathF.PI / 2 && fov.AngleDown < fov.AngleUp && fov.AngleUp < MathF.PI / 2;
    }

    internal Result Submit(uint generation, bool visible, Space space, long displayTime, View[] views,
        (int Width, int Height)[] sizes, Swapchain[] chains, End end,
        Session session = default, SetValveDelta? setDelta = null)
    {
        var colors = stackalloc CompositionLayerProjectionView[2];
        var depths = stackalloc CompositionLayerDepthInfoKHR[2];
        for (int eye = 0; eye < 2; eye++)
        {
            var (width, height) = sizes[eye];
            var image = new SwapchainSubImage { Swapchain = chains[eye],
                ImageRect = new Rect2Di { Extent = new Extent2Di { Width = width, Height = height } } };
            colors[eye] = new CompositionLayerProjectionView { Type = StructureType.CompositionLayerProjectionView,
                Pose = views[eye].Pose, Fov = views[eye].Fov, SubImage = image };
            var (_, near, far) = planes[eye];
            if (!visible || !CanSubmit(eye, generation, views[eye], chains[eye + 2])) continue;
            image.Swapchain = chains[eye + 2];
            depths[eye] = new CompositionLayerDepthInfoKHR { Type = StructureType.CompositionLayerDepthInfoKhr,
                SubImage = image, MinDepth = 0, MaxDepth = 1, NearZ = near, FarZ = far };
            colors[eye].Next = &depths[eye];
        }
        var projection = new CompositionLayerProjection { Type = StructureType.CompositionLayerProjection,
            Space = space, ViewCount = 2, Views = colors };
        var layer = (CompositionLayerBaseHeader*)&projection;
        var frame = new FrameEndInfo { Type = StructureType.FrameEndInfo, DisplayTime = displayTime,
            EnvironmentBlendMode = EnvironmentBlendMode.Opaque,
            LayerCount = visible ? 1u : 0u, Layers = visible ? &layer : null };
        bool hasDepth = colors[0].Next != null || colors[1].Next != null;
        if (generation != lastGeneration || space.Handle != lastSpace.Handle) Movement.Rebase();
        lastGeneration = generation;
        lastSpace = space;
        ValveResult = null;
        if (hasDepth && setDelta != null)
        {
            var info = new ValveDeltaInfo { Type = (StructureType)1000084000,
                Next = null, Flags = 0, NearZ = 0, FarZ = 0,
                AppSpace = projection.Space, DisplayTime = frame.DisplayTime,
                Delta = Movement.Delta() };
            var movementResult = setDelta(session, &info);
            ValveResult = movementResult;
            if ((int)movementResult < 0 && !reportedValveFailure)
            {
                reportedValveFailure = true;
                Console.WriteLine("[VulkanStory] xrSetAppSpaceDeltaPoseVALVE failed: " + movementResult);
            }
        }
        var result = end(&frame);
        Movement.Finish(hasDepth && result == Result.Success);
        Array.Clear(planes);
        return result;
    }
}
