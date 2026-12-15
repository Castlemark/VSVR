using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    internal static readonly bool SharedOpenXrShadowsEnabled =
        Environment.GetEnvironmentVariable("VULKANSTORY_OPENXR_SHARED_SHADOWS") != "0";

    private OpenXrShadowCascade farOpenXrShadow, nearOpenXrShadow;
    private bool loggedSharedOpenXrShadows;

    private struct OpenXrShadowCascade
    {
        public FrameBufferRef? Target;
        public long PipelineSkipsAtStart;
        public bool Completed;
        public bool Reused;
    }

    internal void RenderOpenXrShadowStage(ClientMain client, EnumRenderStage stage, float delta)
    {
        var xr = Device.OpenXr!;
        // Different eye extents can change the stock cascade's aspect or use
        // different framebuffer sets. Keep the ordinary replay in either case.
        if (Graphics.ModsRequireFullReplay || !ReferenceEquals(client, eyeClient) || xr.EyeExtent(0) != xr.EyeExtent(1))
        {
            client.TriggerRenderStage(stage, delta);
            return;
        }

        bool near = stage is EnumRenderStage.ShadowNear or EnumRenderStage.ShadowNearDone;
        bool done = stage is EnumRenderStage.ShadowFarDone or EnumRenderStage.ShadowNearDone;
        var kind = near ? EnumFrameBuffer.ShadowmapNear : EnumFrameBuffer.ShadowmapFar;
        ref var cascade = ref (near ? ref nearOpenXrShadow : ref farOpenXrShadow);

        if (OpenXrEye == 1 && done && cascade.Reused)
        {
            Graphics.RestoreSharedShadowFramebufferState();
            return;
        }

        FrameBufferRef? target = platform.FrameBuffers is { } buffers && (int)kind < buffers.Count
            ? buffers[(int)kind] : null;
        if (OpenXrEye == 0)
        {
            if (!done)
            {
                cascade.Target = target;
                cascade.PipelineSkipsAtStart = Device.PipelineDrawsSkipped;
            }

            client.TriggerRenderStage(stage, delta);
            if (done)
                cascade.Completed = target is { Disposed: false, DepthTextureId: > 0 } &&
                    ReferenceEquals(target, cascade.Target) && cascade.PipelineSkipsAtStart == Device.PipelineDrawsSkipped;
            return;
        }

        if (!done && cascade.Completed && target is { Disposed: false, DepthTextureId: > 0 } &&
            ReferenceEquals(target, cascade.Target))
        {
            // Both eyes use the stock world-origin/light frustum and caster
            // coordinates. Retain its depth attachment and published matrices.
            cascade.Reused = true;
            if (VulkanStory.Render.Vulkan.Vr.XrRuntime.ProfileTimedRun) Graphics.PairWork.ReusedCascades++;
            if (!loggedSharedOpenXrShadows)
            {
                loggedSharedOpenXrShadows = true;
                platform.Logger.Notification("VulkanStory XR: reusing completed first-eye shadow cascades.");
            }
            return;
        }
        client.TriggerRenderStage(stage, delta);
    }
}
