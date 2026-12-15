# 08: Verify the combined headset path

**What to build:** Establish that the integrated renderer removes duplicate work without changing the headset experience, and report its measured cost against baseline.

**Blocked by:** 02, 04, 05, 06, 07

**Status:** claimed

- [ ] Use simulated stereo captures for asymmetric visibility, unequal eye sizes, motion, temporal independence and UI. Exercise isolated and full replay, checking ordering, diagnostics and once-only updates.
- [ ] GPU captures show one draw across both views for eligible stock terrain and entities, and no finished-image flip or copy in menus, gameplay or replay.
- [ ] Confirm clear initialization failure for unsupported output and no projection for an incomplete pair.
- [x] Confirm real headset parity for orientation, SDR color, depth, transparency, motion, gaze and UI alignment. Simulation alone cannot establish parity.
- [ ] Compare timed OpenXR baseline and candidate runs in **foggy village story** with matched viewpoint, movement, eye sizes, quality, runtime and profiling settings. Report CPU render times, GPU timings and submission FPS. Require work reduction and visual parity, not a fixed FPS gain.
- [x] Follow the full build and scripted deployment rules. Use only the normal installation and existing profile with explicit permission for deployment, game runs and save or settings changes. Report blocked checks rather than claiming a pass.

## Comments

Runtime acceptance for 01-07 is consolidated here by agreement. Windows packaging passed; all 358 modules passed Vulkan 1.3 validation with the renderer's required scalar block layout. Evidence: `artifacts\mv08-4346a91-1739` (six build logs, `spirv-scalar.log`, stage and package). No runtime checks inferred from compilation.

Check actual sharing at the Recommended Eye Size, including a stock non-blended opaque pool and animated entities. Capture replay reasons for alpha blending, OIT and layer memory limits. Check that explicit shared mod effects run once; legacy draw callbacks cannot be assumed free of hidden side effects.

Headset test of d0129f8 crashed with `Stereo terrain target changed mid-pair` after shared liquid depth and opaque pass 1. A changed attachment mask reproduced the exception against the deployed renderer; the actual differing attachment was not logged. Reject incompatible layers before issuing writes and replay the affected draw.

Partial verification at `0c680de` (normal installation, user-approved pinned disposable world instead of foggy village story):

- `artifacts\verify08-gpu`: GFXReconstruct frame 490, command 398183, single indexed indirect body draw under view mask 3. Buffer 98504 offset 44020 contains 660 indices, one instance and eye mask 3. The preceding terrain commands in that recording had 393 both-eye, 45 left-only and 45 right-only ranges. Early frame 30, gameplay and `artifacts\verify08-unequalTaa` replay frame 490 render into eye images 49 and 52 without transfer writes to them. Early frame is not confirmed to be the interactive menu.
- `artifacts\verify08-equalTaa` and `artifacts\verify08-unequalTaa`: simulated fallback to TAA at 1440x1600 with matching or 1536x1472 right eye. Per-pair receipts show separate history buffers, asymmetric projections, matched jitter and valid motion on reusable pairs. Attempts 2, 4 and 7 read their own prior outputs. Attempt 5 withheld the incomplete pair; attempts 3 and 6 reset at phase zero. The generic headless receipt failed its staged-mod check despite the installed mod loading. These are individual observations, not a passing end-to-end harness result.
- `artifacts\mv3-c\corrected`: 90.77 submissions/s, 7.839 ms GPU span and 4.586 ms render-thread dispatch versus 89.88, 7.973 and 4.526 respectively for `artifacts\mv08-p2-e` live/compact. Not a demonstrated speedup. The physical run had 7,853 ordering rejections and zero shared bodies. Simulation reproduced ordered replay and also demonstrated sharing, but did not identify the first blocking draw in the physical run.
- The user confirmed orientation, SDR color, depth, transparency, motion, gaze and UI alignment on the corrected physical run of `0c680de`. No additional headset run required for that criterion. Full package, deployment backup and simulated UI receipts (26 Hotbar and 12 HUD checks) are under `artifacts\mv3-c`.
- Still outstanding: first ordering barrier, targeted mod ordering/once-only behavior, unsupported output startup, interactive menu evidence and a targeted moving-object capture. No fixed FPS threshold.
