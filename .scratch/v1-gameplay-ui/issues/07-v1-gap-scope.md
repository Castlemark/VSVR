# V1 gameplay and UI gap scope

Type: grilling
Status: resolved
Blocked by: [V1 locomotion and tracking](03-locomotion-and-tracking.md), [V1 gameplay input and interaction](04-gameplay-input-and-interaction.md), [V1 menus and dialogs](05-menus-and-dialogs.md), [V1 gameplay HUD](06-gameplay-hud.md)

## Question

Given the agreed behaviors and evidence of current implementation, which missing capabilities and reported gameplay or UI defects must be addressed for V1, which are deferred, and what functional acceptance distinguishes each required group from an incomplete result?

## Answer
## Decision
The V1 gap is primarily missing gameplay input/tracking and incomplete interaction—not the existence of stereo rendering or VR panels. The checked-in inventory is in `artifacts/research/v1-current-gameplay-ui-inventory.md`; it confirms stereo rendering and substantial menu/dialog/HUD presentation, but the current OpenXR gameplay action path, room-scale mapping, local avatar mapping, full stock UI input and agreed HUD interaction are absent or incomplete.

Required V1 capability groups and their user-agreed observable outcomes are captured in the linked decisions:
- **Tracked gameplay input and targeting** (`V1 single-player gameplay scenarios`, `V1 gameplay input and interaction`): stock single-player actions available through native tracked-controller interaction and remappable controller bindings, with configurable primary hand, controller-directed target selection, stock action rules, and Steam Frame plus generic OpenXR profile support.
- **Locomotion/tracking** (`V1 locomotion and tracking`): standing room-scale and joystick locomotion concurrently; physical crouch and button sneak; physical facing and remappable snap/smooth turning; no teleport or seated-mode requirement.
- **Local avatar pose**: plausible local pose from headset/controller tracking is in scope, but detailed visible behavior is not yet decided. That remaining decision is tracked in `V1 local avatar pose from headset and controllers`.
- **Stock UI interaction** (`V1 menus and dialogs`): complete stock menu/dialog workflows, controller pointer and button navigation, text entry with an in-game VR keyboard, and standard game/mod widgets including input-capturing dialogs; no general guarantee for custom-rendered UI that bypasses those APIs.
- **HUD interaction** (`V1 gameplay HUD`): controller-ray hotbar selection in ordinary play without also triggering a world action; stock click-and-drag slot behavior when inventory is open. Other listed HUD information remains display-only.

**Known-issue disposition:** the user reports the minimap blank patch, minimap relief ripple, and character-equipment appearance/slide issues are fixed. These reports are not independently verified, and `docs/ROADMAP.md` still lists them. The old viewport-aligned full-map wobble is not applicable to the current world-anchored build. The focus-loss block-selection problem is covered by the agreed controller-directed aiming path rather than a separate V1 fix. No other current V1-specific reported defect was identified in this decision; unrelated renderer/performance/reliability defects remain outside the destination unless they prevent a required capability.

**Out of scope:** mod-added gameplay actions and a general third-party VR action API; seated mode; teleport locomotion; compatibility guarantees for custom-rendered mod UI; multiplayer; standalone release-readiness/performance/stability; ray tracing, shader packs and unrelated desktop features.

The remaining map work is now sharp: finish the local avatar pose decision in `V1 local avatar pose from headset and controllers`, then decide the dependency-ordered feature/defect groups in `V1 implementation sequence`. No implementation plan details or algorithms are selected here. No code, game, build or tests were run.

User input: What is the gap?
