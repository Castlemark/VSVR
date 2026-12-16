# V1 shared OpenXR input and tracking

**Status:** All six tickets resolved. Re-review found no blockers at `7de5f6d`.

## Delivered

- **Tracking:** One input snapshot per frame includes headset and both controllers' poses, tracking validity and action states, independent of panel rendering.
- **Menu Pointer:** Switching Primary Hand leaves physical bindings in place. The pointing trigger or select button retains primary click, even during secondary capture.
- **Controller Layouts:** In-game settings support per-profile bindings, modifiers and conflict confirmation for 120 stock commands across Steam Frame, Touch and Simple Controller.

## Verified

- **Builds:** Game and Mod Release builds passed. All four focused input bridge regression cases passed, covering both click release orders and fallback control availability and assignment.
- **Headset:** On deployed build `b58f3b4`, the user confirmed hand switching and primary clicking with either hand.

## Caveats

- **Not deployed:** `7de5f6d` includes the click priority and fallback control fixes. Runtime binding acceptance, restart persistence, modifier recovery and tracking loss during a drag remain unverified on hardware.
- **Scope:** Gameplay actions report input only. Jump does not move the player in this workflow; its action transition was not independently verified.
