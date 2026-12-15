# 04: Qualify OpenXR frame generation

**What to build:** Keep frame generation off in VR unless a pinned provider can use independent eye contexts and present complete generated stereo pairs through a supported OpenXR path.

**Blocked by:** 01: Render stereo with per-eye TAA

**Status:** resolved

- [ ] Determine whether any pinned provider supports both independent eye contexts and presentation of complete generated stereo pairs to OpenXR. Existing desktop swapchain paths and paired mono contexts do not qualify.
- [ ] Enable only if correct generated-pair delivery is verified on a real OpenXR headset using the approved normal-client Windows workflow. A desktop mirror, simulated stereo, or PC submission count alone is not delivery evidence.
- [ ] Record the outcome and leave VR frame generation off if no provider qualifies or evidence is missing. In either outcome, preserve desktop frame generation and existing vendor latency pacing.

## Comments

**Source qualification: no pinned provider qualifies.** None integrates independent eye histories with delivery of complete app-generated stereo pairs to real OpenXR.

- **DLSS-G:** [Streamline 2.14.1](../../../sdk/streamline/docs/ProgrammingGuideDLSS_G.md#50-tag-all-required-resources) supports independently tagged viewports writing to one backbuffer, not multiple swapchains. The [pinned ReScaleFrame bridge](../../../sdk/rescaleframe/runtime/vulkan/streamline/bridge.cpp) uses viewport 0 and intercepts `vkQueuePresentKHR`. The [raw NGX Vulkan helper](../../../sdk/dlss/include/nvsdk_ngx_helpers_dlssg_vk.h) takes a feature handle and an app-provided interpolation output image; that is not the integrated DLSS-G route or evidence of XR stereo delivery.
- **FSR 3 FG:** [FidelityFX Vulkan 1.1.4](../../../sdk/fidelityfx-vk/ffx-api/include/ffx_api/ffx_framegeneration.h) exposes context creation and dispatch to app-provided output images; the [direct bridge](../../../sdk/rescaleframe/runtime/vulkan/fsr3/bridge.cpp) writes one image. The [managed session](../../../sdk/rescaleframe/runtime/managed/ReScaleFrame.Vulkan/FrameGeneration/FrameGenerationSession.cs) owns one interpolation context and queues one output to [desktop Vulkan presentation](../../../src/VulkanStory.Render.Vulkan/VulkanDevice.FrameGeneration.cs#L241-L280). A second mono context would not supply the missing XR pair submission.
- **XeSS-FG:** The [pinned XeSS SDK](../../../sdk/xess/inc/xess_fg/xefg_swapchain_d3d12.h) wraps a D3D12/DXGI swapchain. The [bridge](../../../sdk/rescaleframe/runtime/vulkan/xess-fg/bridge.cpp) initializes it for a window and calls DXGI `Present`; it does not return generated eye images for app submission to XR.

[OpenXR presentation](../../../src/VulkanStory.Render.Vulkan/Vr/OpenXrRuntime.cs#L659-L706) releases the runtime eye images and submits one two-view projection at the predicted display time only when both rendered eyes were copied. [VulkanDevice](../../../src/VulkanStory.Render.Vulkan/VulkanDevice.cs#L1404-L1428) finishes that submission before the separate desktop FG paths; none feeds the XR eye copies. The pinned OpenXR header's [space warp](../../../sdk/openxr/include/openxr/openxr.h#L6176) and [frame synthesis](../../../sdk/openxr/include/openxr/openxr.h#L6750) extensions supply inputs for runtime synthesis, not a path for app-generated stereo color pairs, and are not used here.

**Guard verified by inspection:** [GameRenderSession](../../../src/VulkanStory.Game/GameRenderSession.cs#L110-L115) sets `StereoRendering` for both real OpenXR and simulated stereo and [skips generation](../../../src/VulkanStory.Game/GameRenderSession.cs#L254-L255) in either case. [RuntimeFrameGeneration](../../../src/VulkanStory.Game/RuntimeFrameGeneration.cs#L33-L35) also resolves the effective request to `off` in stereo without changing the saved desktop setting. No runtime or latency pacing changes; no builds, game runs, or headset validation.
