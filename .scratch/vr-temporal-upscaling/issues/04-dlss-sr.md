# 04: Evaluate DLSS Super Resolution

**What to build:** Exercise DLSS Super Resolution in controlled stereo validation only, without enabling frame generation or normal VR selection.

**Blocked by:** 02

**Status:** resolved

- [x] Demonstrate independent DLSS contexts and Eye Temporal State across frames, or document the blocker and keep DLSS disabled.
- [ ] If supported, compare DLSS against native in disposable world save on a real OpenXR headset. Confirm active DLSS and reduced Internal Eye Sizes, not fallback.
- [ ] Check eye order, depth and trails during head turns and movement past nearby objects; open menus to check sharpness. Reject cross-eye images, unstable depth or distracting trails.
- [x] Record verdict, reasons, quality, GPU, headset/runtime and comparable frame times where measurable. Missing headset evidence cannot count as a pass.

## Comments

**Blocked at the pinned provider, not a demonstrated NGX limitation. Keep DLSS SR disabled for VR.** In ReScaleFrame `3e3a7de7`, `runtime/managed/ReScaleFrame.Vulkan/Upscale/UpscalerSession.cs:42-43` registers one DLSS host. `IUpscalerBackend.cs:90-104` routes each evaluation through that host's `EnsureFeature` and `Evaluate`. `DlssUpscaler.cs:349-396` reuses its single `_feature` for matching settings (both eyes would share history) or retires it on a mismatch (alternating unequal sizes would lose history). Separate input textures do not fix either case.

`runtime/vulkan/ngx/vulkanstory_ngx.c:460-483` passes individual handles through to NGX. A second standalone host is not a second eye context: `Ngx/NgxLifetime.cs:134-136` refuses a second initialization, and `DlssUpscaler.cs:259-269` describes session adoption as a test seam. The provider needs two independently retained features under one device lifetime, with both retired before shutdown. Verify distinct live handles even for identical plans: DLSS `37495948`, `include/nvsdk_ngx_vk.h:529-532` documents **conditional** `FeatureAlreadyExists`, not a confirmed DLSS failure.

Source review only. No active DLSS pair, quality mode, GPU, headset/runtime, visual comparison or frame timings verified.
