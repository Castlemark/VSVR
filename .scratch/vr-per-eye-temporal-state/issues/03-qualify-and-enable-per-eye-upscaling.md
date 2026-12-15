# 03: Qualify and enable per-eye upscaling

**What to build:** Give VR players temporal upscaling only where a pinned integration can process each eye independently and deliver correct stereo output to a real OpenXR headset.

**Blocked by:** 02: Fall back as a stereo pair

**Status:** resolved

- [ ] Determine which pinned upscalers can run with independent eye contexts and matching per-eye scene, depth, motion, jitter, and output dimensions. Do not treat successful desktop or single-context evaluation as stereo support.
- [ ] Enable only providers verified to deliver correct paired output on a real OpenXR headset. Verify normal motion, history resets, and consistent fallback at the stereo-pair seam; simulated output and desktop mirrors do not qualify a provider.
- [ ] For real-headset checks, use the full Windows package workflow, approved scripted build swap, and normal client and profile with `disposable world save`. Obtain required approval before launching or changing settings.
- [ ] Record the qualification outcome. Leave providers without qualifying evidence disabled, including when no candidate qualifies; the stereo-wide fallback remains usable.

## Comments

**Source qualification: none.** At ReScaleFrame pin `3e3a7de7`, no backend has an end-to-end stereo upscaling path. The raw SDK handles below are building blocks for separate histories, not proof that two contexts work together or that their outputs reach OpenXR.

| Provider | Raw SDK capability vs. pinned integration |
|---|---|
| DLSS SR | [NGX Vulkan](../../../sdk/dlss/include/nvsdk_ngx_vk.h#L510-L540) creates individually addressed feature handles; its API warns that some features may reject a second creation with identical parameters. [DlssUpscaler](../../../sdk/rescaleframe/runtime/managed/ReScaleFrame.Vulkan/Upscale/DlssUpscaler.cs#L349-L396) retains one feature, and the [Vulkan evaluator](../../../src/VulkanStory.Render.Vulkan/VulkanDevice.Dlss.cs#L229-L288) binds one color/depth/motion/output set for that dispatch. Two equal-sized eyes would not get separate histories by calling it twice. |
| FSR 3.1 | [FidelityFX Vulkan](../../../sdk/fidelityfx-vk/ffx-api/include/ffx_api/ffx_api.h#L130-L153) creates and dispatches by context. [Fsr3Backend](../../../sdk/rescaleframe/runtime/managed/ReScaleFrame.Vulkan/Upscale/Fsr3Backend.cs#L101-L128) holds one context and converted-motion image for its plan; the [Vulkan evaluator](../../../src/VulkanStory.Render.Vulkan/VulkanDevice.Fsr3.cs#L141-L181) resolves one image set using device-owned mask scratch and one jitter/reset packet. No eye owns a separate dispatch context. |
| FSR 4 | The [FidelityFX API](../../../sdk/fidelityfx/Kits/FidelityFX/api/include/ffx_api.h#L142-L165) also dispatches by context. This host uses [one DX12 runtime/effect per backend plan](../../../sdk/rescaleframe/runtime/managed/ReScaleFrame.Vulkan/Upscale/Fsr4Backend.cs#L77-L103) via the [DX12 bridge](../../../sdk/rescaleframe/runtime/vulkan/fsr4/bridge.cpp#L429-L485), not native Vulkan SR. The [Vulkan exchange](../../../src/VulkanStory.Render.Vulkan/VulkanDevice.Fsr4.cs) rotates [three shared image sets behind one fence](../../../src/VulkanStory.Render.Vulkan/Upscale/Fsr4SharedFrames.cs#L48-L81) for GPU reuse, not independent eye histories. |
| XeSS SR | [XeSS Vulkan](../../../sdk/xess/inc/xess/xess_vk.h#L173-L246) initializes and executes against an explicit context handle. [XessBackend](../../../sdk/rescaleframe/runtime/managed/ReScaleFrame.Vulkan/Upscale/XessBackend.cs#L211-L240) owns one context and one plan-sized color/depth/motion/output set; the [Vulkan evaluator](../../../src/VulkanStory.Render.Vulkan/VulkanDevice.Xess.cs) stages and executes one view at a time into that context, with no second eye history. |

[RuntimeUpscalers](../../../src/VulkanStory.Game/RuntimeUpscalers.cs) passes one primary scene/depth, SDK-prepared motion, temporal constants and output to [one session with one selected backend and allocated plan](../../../sdk/rescaleframe/runtime/managed/ReScaleFrame.Vulkan/Upscale/UpscalerSession.cs). [OpenXR eye replay](../../../src/VulkanStory.Game/GameRenderSession.OpenXr.cs#L213-L240) selects each eye’s raster targets and Eye Temporal State for built-in TAA, but [XR framebuffer allocation](../../../src/VulkanStory.Game/GameGraphicsAdapter.DefaultFramebuffers.cs#L200-L254) skips vendor planning and the [stereo post tail](../../../src/VulkanStory.Game/GameRenderSession.cs#L359-L384) never calls vendor SR. No backend receives matching per-eye scene, depth, motion, applied jitter and independently sized outputs (including unequal eye extents), or routes two upscaled outputs to the XR pair.

**Enablement blockers:** independent eye contexts and matching per-eye dispatch/output wiring are absent, and there is no real OpenXR headset evidence of correct paired delivery, normal motion, history resets or pair-wide fallback with a vendor active. [The existing stereo gate](../../../src/VulkanStory.Game/RendererSettings.cs#L278-L297) stays off for vendor SR; an unavailable request falls back to built-in TAA for both eyes when usable, otherwise non-temporal stereo, without changing saved desktop choices. Source review only; no runtime changes or tests.
