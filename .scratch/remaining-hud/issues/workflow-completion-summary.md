# Implement remaining HUD elements

## Delivered

- **Status:** All five tracker tickets are marked resolved. The latest implementation was pushed to `origin/remaining-hud` at `dea015c`; the subsequent acceptance review found two open minimap defects.
- **Aim:** Optional stereo crosshair follows stock gameplay aim. Stock block info and hints sit above the selected block, independent of the mouse hit point, and orient from headset position. Entity prompts retain their existing placement.
- **HUD layout:** Passive chat sits above the hotbar at 1.5× with stock visibility. The heading-up minimap sits below it in a fixed square frame and shares the hotbar's gaze and fade. Both reuse the existing panel depth settings; the minimap also shares the full map's world-anchored relief grid.
- **Scope:** These changes are VR presentation only. No new gameplay bindings or targeting rules; interactive chat and the full map remain in the Dialog Workspace. The stacked layout, shared gaze, heading-up map, and block-top prompts supersede the corresponding decisions in the [original spec](../spec.md).

## Verification

- **Earlier builds:** Normal-client simulated stereo runs passed for crosshair, Aim Prompts, passive chat, and minimap, including relief and visibility transitions. The OpenXR-off desktop check passed using simulated mouse grab. These runs predate the latest relief projection.
- **Latest build:** 59 focused map and composition tests passed; both projection shader variants linked. The full Windows package was built and installed with a rollback backup at `artifacts\runs\hud-world-grid-install-20261205224346090\deploy-backup`. The game was not launched for that deployment.

## Open caveats

- **Review findings:** Character-forward terrain projects toward the near edge instead of the far edge. Rotated relief can also leave a raised lip where it meets the fixed frame. Neither finding was fixed in the reviewed build.
- **Runtime acceptance:** The latest build has no recorded final composed-eye verification of relief and flat missing-tile fallback. Headset confirmation of ripple resolution during movement and turns, comfort, and legibility is still pending.
