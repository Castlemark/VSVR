# 08: Verify the combined headset path

**What to build:** Establish that the integrated renderer removes duplicate work without changing the headset experience, and report its measured cost against baseline.

**Blocked by:** 02, 04, 05, 06, 07

**Status:** claimed

- [ ] Use simulated stereo captures for asymmetric visibility, unequal eye sizes, motion, temporal independence and UI. Exercise isolated and full replay, checking ordering, diagnostics and once-only updates.
- [ ] GPU captures show one draw across both views for eligible stock terrain and entities, and no finished-image flip or copy in menus, gameplay or replay.
- [ ] Confirm clear initialization failure for unsupported output and no projection for an incomplete pair.
- [ ] Confirm real headset parity for orientation, SDR color, depth, transparency, motion, gaze and UI alignment. Simulation alone cannot establish parity.
- [ ] Compare timed OpenXR baseline and candidate runs in **foggy village story** with matched viewpoint, movement, eye sizes, quality, runtime and profiling settings. Report CPU render times, GPU timings and submission FPS. Require work reduction and visual parity, not a fixed FPS gain.
- [ ] Follow the full build and scripted deployment rules. Use only the normal installation and existing profile with explicit permission for deployment, game runs and save or settings changes. Report blocked checks rather than claiming a pass.

## Comments

Runtime acceptance for 01-07 is consolidated here by agreement. Windows packaging passed; all 358 modules passed Vulkan 1.3 validation with the renderer's required scalar block layout. Evidence: `artifacts\mv08-4346a91-1739` (six build logs, `spirv-scalar.log`, stage and package). No runtime checks inferred from compilation.

Check actual sharing at the Recommended Eye Size, including a stock non-blended opaque pool and animated entities. Capture replay reasons for alpha blending, OIT and layer memory limits. Check that explicit shared mod effects run once; legacy draw callbacks cannot be assumed free of hidden side effects.

Headset test of d0129f8 crashed with `Stereo terrain target changed mid-pair` after shared liquid depth and opaque pass 1. A changed attachment mask reproduced the exception against the deployed renderer; the actual differing attachment was not logged. Reject incompatible layers before issuing writes and replay the affected draw.
