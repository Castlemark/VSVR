namespace VulkanStory.Render.Vulkan.Vr;

// An explicit rendering refusal, not a device/session fault or an invariant violation.
internal sealed class XrCompositionException(string message) : InvalidOperationException(message);
