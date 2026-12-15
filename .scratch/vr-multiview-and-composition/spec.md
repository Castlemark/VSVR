# VR multiview and composition

Status: ready-for-agent

## Problem Statement

The renderer draws the world separately for each eye, then flips and copies each finished image into OpenXR. This leaves less frame time for the game. Players need that work reduced without losing depth, missing objects visible to only one eye, or changing how menus and the world look.

## Solution

Use Multiview to draw compatible geometry once for both eyes. Preserve each eye's view and history. Finish every headset scene directly in the runtime's eye images, including when a pass needs per-eye replay. Keep the current sRGB SDR appearance without new settings.

## User Stories

1. As a player, I want shared terrain drawn once so that stereo rendering does less duplicate work.
2. As a player, I want moving entities drawn from the same world update so that both eyes see the same instant.
3. As a player, I want to see around an edge with one eye so that the other eye's occlusion cannot hide an object.
4. As a player, I want each eye's field of view and Recommended Eye Size respected so that depth and framing stay correct.
5. As a player, I want independent Eye Temporal State so that motion does not carry one eye's history into the other.
6. As a player, I want post-effects and Application-side Foveation aligned with each eye so that detail stays where I look.
7. As a mod user, I want incompatible effects replayed in order so that content does not disappear or run twice in one eye.
8. As a player, I want the Menu Panel and Menu Pointer aligned so that I can select what I see.
9. As a player, I want the Gameplay HUD, Pause Panel and In-game Dialog Panels to retain their depth and transparency so that they remain readable.
10. As a player, I want upright images and unchanged brightness and color so that removing the copy has no visible cost.
11. As a player, I want a failed eye pair withheld so that I never see a fresh eye paired with a stale one.
12. As a player, I want a clear startup error if my runtime cannot accept the required output so that I know why VR is unavailable.
13. As a maintainer, I want replay reasons and draw evidence so that I can distinguish compatibility exceptions from lost optimization.
14. As a maintainer, I want matched frame timings so that I can assess savings even when the runtime caps FPS.

## Implementation Decisions

- Require basic Vulkan Multiview for VR. Keep game-specific adaptation outside the renderer. Give the renderer ownership of the geometry needed for shared draws and supply eye-indexed terrain, entity, post-effect and mod-pass inputs.
- Advance shared updates once. Consider geometry visible to either eye, but apply visibility, occlusion, projection and Eye Temporal State independently. Replaying a cached list twice is not Multiview.
- Use Multiview for eligible stock terrain and entity draws. Replay only incompatible passes when safe. If eye layouts, ordering or side effects prevent isolation, select full stereo replay before drawing. Report the scope and reason. Never repeat shared side effects.
- Use Direct Composition for all headset scenes on both drawing paths. Retain separate eye swapchains. Render through non-owning views of acquired, ready images; respect release and teardown boundaries. OpenXR owns the images. Withhold the stereo projection if either eye fails.
- Correct orientation during composition, preserve gaze alignment and apply sRGB encoding exactly once. Remove the finished-image flip and copy, not intermediate effects. Fail XR initialization clearly if no directly renderable sRGB SDR format works.

## Testing Decisions

- Test the stereo frame at the existing client-to-OpenXR boundary. Judge composed eyes, submitted GPU work and reported outcomes, not helper calls or resource layouts.
- Use existing simulated stereo captures for asymmetric visibility, unequal eye sizes, moving entities, temporal independence and UI alignment. Exercise isolated mod replay and unsafe full replay. Verify content, ordering, once-only updates and reported reasons.
- Inspect representative GPU frames for one draw across both views for compatible stock terrain and entities. Verify final writes target the acquired images without a separate flip or copy in menus, gameplay and replay.
- Verify unsupported formats give a clear startup error and an incomplete pair produces no stereo projection. Confirm on a real headset that orientation, SDR color, depth, transparency, motion and gaze alignment match baseline. Simulation cannot establish headset parity.
- Use existing timed OpenXR profiling in **disposable world save**. Match viewpoint, movement, eye sizes, quality, runtime and profiling settings. Report baseline and candidate CPU render times, GPU timings and submission FPS. Require demonstrated work reduction and visual parity, not a fixed FPS gain.

## Out of Scope

Linear output, HDR, color preferences, legacy GPU mode, a copy fallback, a general renderer rewrite and changes to desktop rendering.

## Further Notes

The confirmed sRGB SDR decision supersedes the original linear/HDR request. Use only the normal installation and profile. Follow repository build and deployment rules; game runs, deployment and save or settings changes require explicit permission.
