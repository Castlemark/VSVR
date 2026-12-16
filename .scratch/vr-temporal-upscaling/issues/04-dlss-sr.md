# 04: Evaluate DLSS Super Resolution

**What to build:** Exercise DLSS Super Resolution in controlled stereo validation only, without enabling frame generation or normal VR selection.

**Blocked by:** 02

**Status:** resolved

- [x] Demonstrate independent DLSS contexts and Eye Temporal State across frames, or document the blocker and keep DLSS disabled.
- [x] If supported, compare DLSS against native in disposable world save on a real OpenXR headset. Confirm active DLSS and reduced Internal Eye Sizes, not fallback.
- [x] Check eye order, depth and trails during head turns and movement past nearby objects; open menus to check sharpness. Reject cross-eye images, unstable depth or distracting trails.
- [x] Record verdict, reasons, quality, GPU, headset/runtime and comparable frame times where measurable. Missing headset evidence cannot count as a pass.

## Comments

**Qualified.** The player confirmed all four providers look good on the headset following the sky and cloud corrections. This supersedes the earlier failed verdicts. Timings below are from earlier runs, not the final visual check.

**Cloud correction, not headset approval.** The equal-size raster switched transparency textures by eye even though both eyes used the same transparent framebuffer. Keep its attached accumulation and reveal textures with that framebuffer; keep SDK targets independent. Simulated DLSS Balanced at noon reproduced black clouds before reconstruction in 29–30% of the left sky and none of the right. After correction, all six samples had zero black sky pixels (`artifacts/runs/cloud-noon1` and `cloud-noon2`, `--clouds`). Weather differed between runs.

**Headset retest failed (`f8174a0`).** The player saw black clouds in the left eye and correct clouds in the right. This is not confirmation that the earlier horizon defect persisted or that other providers have the same cloud defect. SteamVR/OpenXR, RTX 4080, DLSS Balanced, 2032x2032 to 3504x3504 per eye, distinct DLSS handles, 4,299 submissions in 60 seconds. `artifacts/runs/xr-consolidated1-dlss` has timing and logs but no eye images. Keep DLSS disabled.

**Shared sky correction (04–07), not headset approval.** Split workspaces inherited the preceding eye's liquid depth during the sky draw. With the current eye bound explicitly, simulated Balanced captures for all four providers matched the correct eye on >99.7% of distinguishable dark sky pixels (DLSS previously <1%). The daylight clear-depth defect went from 29 pixels to zero at the reproduced heading. See `artifacts/runs/sky-angle-dlss` and `sky-bound-{dlss,fsr3,fsr4,xess,off}`. The replay used headset views but not the exact original game heading. Retest the horizon, stereo motion and menus on the headset before qualification.

Capture-free simulated 3504x3504 comparison (`sky-perf-{off,balanced,performance}`): median GPU spans 8.71/12.47/14.16 ms across 50 interior intervals. DLSS reconstruction alone took 4.52/6.49 ms for Balanced/Performance. Native used multiview terrain; split workspaces replayed terrain per eye. These measurements do not isolate headset pacing or explain the SDK's internal model choice.

**Headset verdict: failed.** The user saw dark doubled rectangles above the horizon with all four providers, absent at native. This supersedes the pending verdict below. SteamVR/OpenXR, RTX 4080, disposable save, 3504x3504 per eye. Native averaged 11.89 ms per stereo submission; DLSS Balanced (2032x2032) 14.62 ms and Performance (1752x1752) 17.81 ms. Both views dispatched with distinct handles. These are 60-second submission averages, not GPU timings. See `artifacts/runs/xr-balanced-1200-{native,dlss}` and `artifacts/runs/xr-performance-dlss-20261216-121051`. No paired image captures from these runs. Keep disabled pending correction and visual retest.

**Stereo harness passed; normal VR remains disabled pending headset qualification.** This supersedes the source-only blocker at ReScaleFrame `3e3a7de7`: a single retained feature would share history for identical plans or discard history on alternate sizes. The local patch lends one initialized NGX session to two views with independent features and parameter blocks.

On RTX 4080, both Quality eyes used 960x1067 to 1440x1600 with distinct stable NGX handles. Asymmetric 1440x1600 and 1536x1472 outputs passed Quality, Balanced, Performance and Ultra Performance. The checker verified per-eye vendor output, resets and Quality HUD/panel composition against simulated-native. Rejection after right-eye dispatch dropped the pair and recovered to native. Each DLSS run logged one successful NGX shutdown. Desktop upscaling and frame generation stayed off.

Evidence: `artifacts/runs/sr-dlss-{equal,quality,balanced,performance,ultraperformance,failure,ui-native}` on the disposable save. Over 60 seconds the matched native and Quality captures averaged 80.12 and 76.93 stereo submissions/s respectively (12.48 and 13.00 ms per submission, not GPU or headset frame times). No real OpenXR headset run yet.
