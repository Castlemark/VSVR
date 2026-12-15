# 08: Verify the combined headset path

**What to build:** Establish that the integrated renderer removes duplicate work without changing the headset experience, and report its measured cost against baseline.

**Blocked by:** 02, 04, 05, 06, 07

**Status:** resolved

- [x] Use simulated stereo captures for asymmetric visibility, unequal eye sizes, motion, temporal independence and UI. Exercise isolated and full replay, checking ordering, diagnostics and once-only updates.
- [x] GPU captures show one draw across both views for eligible stock terrain and entities, and no finished-image flip or copy in menus, gameplay or replay.
- [x] Confirm clear initialization failure for unsupported output and no projection for an incomplete pair.
- [x] Confirm real headset parity for orientation, SDR color, depth, transparency, motion, gaze and UI alignment. Simulation alone cannot establish parity.
- [x] Compare timed OpenXR baseline and candidate runs using the approved pinned disposable world in place of **foggy village story**. Report render-thread time, GPU timings and submission FPS. Require work reduction and visual parity, not a fixed FPS gain.
- [x] Follow the full build and scripted deployment rules. Use only the normal installation and existing profile with explicit permission for deployment, game runs and save or settings changes. Report blocked checks rather than claiming a pass.

## Comments

Runtime acceptance for 01-07 is consolidated here by agreement. Windows packaging passed; all 358 modules passed Vulkan 1.3 validation with the renderer's required scalar block layout. Evidence: `artifacts\mv08-4346a91-1739` (six build logs, `spirv-scalar.log`, stage and package). No runtime checks inferred from compilation.

Check actual sharing at the Recommended Eye Size, including a stock non-blended opaque pool and animated entities. Capture replay reasons for alpha blending, OIT and layer memory limits. Check that explicit shared mod effects run once; legacy draw callbacks cannot be assumed free of hidden side effects.

Headset test of d0129f8 crashed with `Stereo terrain target changed mid-pair` after shared liquid depth and opaque pass 1. A changed attachment mask reproduced the exception against the deployed renderer; the actual differing attachment was not logged. Reject incompatible layers before issuing writes and replay the affected draw.

Verification at `0c680de` (normal installation, user-approved pinned disposable world instead of foggy village story):

- `artifacts\verify08-gpu`: GFXReconstruct frame 490, command 398183, single indexed indirect body draw under view mask 3. Buffer 98504 offset 44020 contains 660 indices, one instance and eye mask 3. The preceding terrain commands in that recording had 393 both-eye, 45 left-only and 45 right-only ranges. Early frame 30, gameplay and `artifacts\verify08-unequalTaa` replay frame 490 render into eye images 49 and 52 without transfer writes to them. Early frame is not confirmed to be the interactive menu.
- `artifacts\verify08-equalTaa` and `artifacts\verify08-unequalTaa`: simulated fallback to TAA at 1440x1600 with matching or 1536x1472 right eye. Per-pair receipts show separate history buffers, asymmetric projections, matched jitter and valid motion on reusable pairs. Attempts 2, 4 and 7 read their own prior outputs. Attempt 5 withheld the incomplete pair; attempts 3 and 6 reset at phase zero. The generic headless receipt failed its staged-mod check despite the installed mod loading. These are individual observations, not a passing end-to-end harness result.
- `artifacts\mv3-c\corrected`: 90.77 submissions/s, 7.839 ms GPU span and 4.586 ms render-thread dispatch versus 89.88, 7.973 and 4.526 respectively for `artifacts\mv08-p2-e` live/compact. Not a demonstrated speedup. The physical run had 7,853 ordering rejections and zero shared bodies. Simulation reproduced ordered replay and also demonstrated sharing, but did not identify the first blocking draw in the physical run.
- The user confirmed orientation, SDR color, depth, transparency, motion, gaze and UI alignment on the corrected physical run of `0c680de`. No additional headset run required for that criterion. Full package, deployment backup and simulated UI receipts (26 Hotbar and 12 HUD checks) are under `artifacts\mv3-c`.

Follow-up diagnostics under `artifacts\t08-diag`:

- `menu`: interactive `GuiScreenMainRight` frame 200 drew directly to eye images 47 and 50. Menu, gameplay and replay used negative viewport heights for orientation, with no transfer into the eye images. Injecting only HDR and linear UNORM candidates into the startup format selector produced the required sRGB SDR error. This exercised selection, not a physical runtime with unsupported formats.
- `mods`: two opaque callbacks ran in registration order with one preparation per pass and one draw per eye. All 145 pairs matched the expected sequence: isolated replay for 1-69, full replay for shared effects at 70-139, then no callbacks after removal.
- `motion`: pairs 1 and 2 had unchanged camera matrices and zero camera delta. Both eyes recorded depth-matched motion above three pixels. An unscheduled right-eye entity drew after all three prefix reservations matched, forcing later bodies to replay in order. This explains a reproduced zero-sharing case, not necessarily every rejection on hardware.
- The original installed package and every client payload hash were verified after restoration. Temporary instrumentation was removed. The user accepted the comparison and requested separate tracking of the [startup obstruction](09-startup-eye-obstruction.md), which also appeared during full replay.

## Review follow-up

Local evidence under `artifacts\review-final` (normal installation, fresh copies of the approved pinned world):

- `red` and `terrain`: the `missing-terrain` probe in `docs\headless-harness.md` omits the last direct right pool whenever requested from attempt 2. Before the fix, attempts 2-7 all failed submission. Pair cleanup erased the outstanding work without disabling direct pairing. The final package withheld only attempt 2 and submitted both eyes on 3-7 using ordered replay. Framebuffer recreation remains the reset point.
- Ticket 07, `wall`: a temporary eye-local opaque `StereoMesh` wrote Primary color and depth. The magenta rectangle spanned X -0.24 to 0 m at Z -0.35 m, with fixed yaw and 1440x1600 eyes. Frame 490 queue submission 399619 used command buffer 229 with one 39-index draw (398408, one instance, view mask 3). Earlier recordings were not submitted. At row 750 of pair 4 the left/right spans were 432-864 and 140-572, within two pixels of predicted edges. No fallback callback ran.
- Ticket 05, `cross\cross.png`: rows show pairs 1, 2, 3, 4, 6 and 7, left/right columns. A stock trader moved laterally at 4 m behind the same edge. Pair 3 showed the trader around the edge only on the right. Both eyes saw matching head, arm and clothing poses after emergence. Pair 7's upper-body crop matched best at 187 pixels of horizontal disparity (predicted 186.7). Faint shading followed the hidden silhouette on the color/depth-only wall. This verifies visible pose and placement, not the cause of that shading or a shared GPU draw for this specific trader.

The mesh and trader used temporary fixtures removed before the final build. These checks use individual eye images, GPU commands and submission receipts, not a passing generic staged-mod receipt.
