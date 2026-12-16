# 07: Evaluate XeSS

**What to build:** Exercise XeSS reconstruction in controlled stereo validation only, honoring XeSS quality sizing without frame generation.

**Blocked by:** 02

**Status:** resolved

- [x] Demonstrate independent XeSS contexts and Eye Temporal State across frames and per-eye sizing for supported quality choices, or document the blocker and keep XeSS disabled.
- [x] If supported, compare against native in disposable world save on a real OpenXR headset. Confirm active XeSS and reduced Internal Eye Sizes, not fallback.
- [x] Verify correct eye order, stable depth, no cross-eye imagery or distracting trails during head turns and movement past nearby objects, and sharp menus when opened.
- [x] Record verdict, reasons, quality, GPU, headset/runtime and comparable frame times where measurable. Missing headset evidence cannot count as a pass.

## Comments

**Qualified.** The player confirmed all four providers look good on the headset following the sky and cloud corrections. This supersedes the earlier failed verdict. Timings below predate that confirmation.

**Headset verdict: failed.** Supersedes pending results below. The user saw dark doubled rectangles above the horizon, absent at native. SteamVR/OpenXR, RTX 4080, disposable save: XeSS Balanced submitted both eyes at 1752x1752 to 3504x3504, averaging 15.26 ms per stereo submission versus native 11.89 ms over 60 seconds. See `artifacts/runs/xr-balanced-1200-{native,xess}`. Keep disabled pending correction and visual retest.

Controlled check: request Quality with unequal Recommended Eye Sizes. Require two successful context creations, each eye's reduced SDK plan and successful execution on consecutive moving frames. Reject a pair and require both histories to restart. Repeat for the other reduced XeSS modes; Native AA is not evidence of upscaling. These checks do not establish headset image quality.

Source assessment only: ReScaleFrame `3e3a7de7`, `runtime/managed/ReScaleFrame.Vulkan/Upscale/UpscalerSession.cs` registers one `xess` backend. Sharing it would mix history at equal sizes or retire the prior plan at unequal sizes. `XessBackend.cs` (`BringUp`, `TryPlan`, `Evaluate`, `RetireFeature`) owns the handle and intermediate textures per instance, queries `xessGetOptimalInputResolution` and defers context destruction. Two instances are feasible to try on the negotiated device. XeSS `de0fb9c1`, `doc/xess_sr_developer_guide_english.md` § Thread safety requires serialization on the initialization thread.

Integrated harness: RTX 4080, normal client, disposable save, simulated OpenXR views. Ultra Quality+, Ultra Quality, Quality, Balanced, Performance and Ultra Performance passed with unequal sizes. Equal-size Quality and right-eye failure after SDK dispatch passed. Quality HUD and inventory compared against native. See `artifacts/runs/sr05-xess*`, `sr05-native` and `sr05-fail-xess`. Not qualified: real headset visuals and comparable frame times outstanding.
