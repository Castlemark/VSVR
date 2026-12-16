using Silk.NET.OpenXR;

namespace VulkanStory.Render.Vulkan.Vr;

internal sealed class XrFramePacing
{
    internal static readonly string? OutputPath = XrRuntime.TimedValidationRequested
        ? Environment.GetEnvironmentVariable("VULKANSTORY_OPENXR_PACING_TRACE") : null;

    internal Frame Sample;

    // Walk the actual projection view chain, including vectors after KHR depth.
    internal static unsafe string Input(void* next)
    {
        string input = "Color";
        while (next != null)
        {
            var header = (BaseInStructure*)next;
            switch (header->Type)
            {
                case (StructureType)1000211000: return "EXT";
                case StructureType.CompositionLayerSpaceWarpInfoFB: return "FB";
                case StructureType.CompositionLayerDepthInfoKhr: input = "Depth"; break;
                default: return "Unknown";
            }
            next = header->Next;
        }
        return input;
    }

    internal struct Frame
    {
        internal string? LeftInput, RightInput;
        internal Result? ValveResult;
        internal float? ActiveHz;
        internal bool HalfRate;
        internal long WaitEnter, WaitExit, BeginEnter, BeginExit, SubmitEnter, SubmitExit;
        internal long EndWithLockEnter, EndWithLockExit, EndEnter, EndExit;
        internal long PredictedDisplayTime, PredictedDisplayPeriod;
        internal ulong RenderTimelineValue;
    }
}
