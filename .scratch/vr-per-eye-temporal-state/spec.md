# VR per-eye temporal state

Status: ready-for-agent

## Problem Statement

OpenXR renders the world from two distinct viewpoints but leaves temporal reconstruction disabled. VR players therefore miss built-in TAA and temporal upscaling. Turning on the desktop path as-is risks mixing the eyes' histories or applying different processing to each eye. Desktop frame generation also does not establish that generated stereo frames can reach the headset.

## Solution

Give each eye its own **Eye Temporal State** and enable built-in TAA on that foundation. Both eyes use a shared jitter phase but retain their own applied jitter, motion vectors, and history. Treat the stereo pair as the unit of fallback and history continuity. Enable a vendor provider only when its pinned integration can process each eye independently and its stereo output has been verified on a real OpenXR headset.

## User Stories

1. As a VR player, I want built-in TAA in both eyes, so that fine world detail shimmers less.
2. As a VR player, I want each eye to retain only its own image history, so that nearby edges do not ghost across viewpoints.
3. As a VR player, I want camera and object motion measured in each eye's own view, so that motion does not smear during head turns or animation.
4. As a VR player, I want both eyes to use the same jitter phase, so that their sampling patterns stay in step.
5. As a VR player, I want each eye's jitter and motion scaled to its render dimensions, so that asymmetric eye targets reconstruct correctly.
6. As a VR player, I want ordinary head movement to preserve history, so that TAA remains useful while looking around.
7. As a VR player, I want a camera cut or world change to clear stale history, so that the old view does not bleed into the new one.
8. As a VR player, I want XR session changes and incompatible eye-size or projection changes to reset both eyes, so that neither reuses incompatible images.
9. As a VR player, I want both histories to restart after an incomplete pair, so that one eye does not reconstruct from newer history than the other.
10. As a VR player, I want a verified upscaler to process both eyes independently, so that I can reduce render cost without sharing history.
11. As a VR player, I want an unavailable or failed upscaler to fall back for both eyes, so that the headset never shows mixed reconstruction modes.
12. As a VR player, I want non-temporal stereo when no temporal mode is requested, so that I can play without reconstruction.
13. As a VR player, I want unsupported frame generation to stay off, so that desktop-generated output is not mistaken for valid headset output.
14. As a VR player, I want HUD and dialog behavior preserved, so that temporal changes do not blur or move the interface.
15. As a desktop player, I want my saved settings and mono rendering unchanged by VR fallback, so that switching back does not require reconfiguration.
16. As a maintainer, I want evidence from both simulated eye outputs and real headset delivery, so that a left-eye mirror or PC submission count cannot qualify a provider.

## Implementation Decisions

- Build the per-eye TAA foundation before enabling vendor providers. Keep temporal continuity tied to the eye across frames, not to the render pass or reusable target that happens to be active.
- Use the same jitter phase for both eyes in a stereo frame. Apply and record jitter in each eye's render pixels. Preserve the existing unjittered motion convention (`previousPixel - currentPixel`) using that eye's own previous view and matching motion inputs.
- Only a complete, usable pair may carry temporal updates forward. An incomplete pair invalidates both updates and restarts the histories and phase on the next usable pair. Also reset on camera cuts; world, XR session, or temporal mode changes; and incompatible eye-size or projection changes. Ordinary tracking motion is not a reset. The exact renderer boundary that makes history reusable remains a design question.
- Select one effective mode for the pair. A requested but unavailable or failed upscaler falls back to built-in TAA when both eyes can use it, otherwise to non-temporal stereo. Apply the same rule to a one-eye failure; never publish mixed-mode output. When neither TAA nor an upscaler is requested, use non-temporal stereo. Do not rewrite saved desktop choices.
- Gate each vendor on two independent eye contexts in the pinned integration and evidence of correct stereo delivery on a real OpenXR headset. Frame generation additionally needs a supported OpenXR presentation path; two desktop mono contexts do not qualify. No provider is presumed to pass.
- Preserve once-per-frame world updates, existing HUD and dialog composition, and desktop mono behavior. Keep the existing game/renderer/provider boundaries and use only pinned SDKs.

## Testing Decisions

- Use the existing normal-client simulated stereo harness at the rendered stereo-pair boundary. Inspect both eye outputs and the pair outcome rather than internal object identities or a left-eye-only mirror. Prefer existing stereo capture and scenario facilities; if they cannot observe both eyes or exercise an incomplete pair, add only the narrow observation or fault trigger needed at that boundary.
- Exercise equal and unequal eye sizes, asymmetric projections, moving views and objects, a discontinuity, an incomplete pair, and an unavailable or one-eye-failing upscaler. Check same-eye continuity during ordinary motion, paired resets and aligned jitter phase, uniform fallback, and unchanged desktop settings and mono output.
- Verify provider eligibility on a real OpenXR headset separately. Simulation, desktop mirror output, and PC submission counts do not prove headset delivery. Use the full Windows package workflow and approved scripted build swap, the normal Vintage Story install and profile, and `disposable world save` for representative world checks. Do not launch or change game settings without the required approval.

## Out of Scope

Vendor latency pacing changes; emulating stereo frame generation with desktop swapchains; unrelated OpenXR timing, UI, and rendering work; and fixing the separate desktop temporal-drop defect.

## Further Notes

The approved [Eye Temporal State](../../GLOSSARY.md) definition is the domain reference. See the [stereo replay notes](../../docs/rendering.md#stereo-rendering), [simulated stereo harness](../../docs/headless-harness.md#simulated-stereo), and [headset delivery criteria](../../docs/vulkanstory-vr-v1-spec.md). Existing desktop frame-generation paths stay off in VR. Which pinned upscalers qualify remains open. This spec supersedes the blanket VR temporal restriction only for modes that meet its gates.
