namespace VulkanStory.Render.Vulkan.Vr;

internal sealed class XrFramePacing
{
    internal static readonly string? OutputPath = XrRuntime.TimedValidationRequested
        ? Environment.GetEnvironmentVariable("VULKANSTORY_OPENXR_PACING_TRACE") : null;

    internal Frame Sample;

    internal struct Frame
    {
        internal long WaitEnter, WaitExit, BeginEnter, BeginExit, SubmitEnter, SubmitExit;
        internal long EndWithLockEnter, EndWithLockExit, EndEnter, EndExit;
        internal long PredictedDisplayTime, PredictedDisplayPeriod;
        internal ulong RenderTimelineValue;
    }
}
