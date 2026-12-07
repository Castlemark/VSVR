# V1 locomotion and tracking

Type: grilling
Status: resolved
Blocked by: [V1 single-player gameplay scenarios](01-v1-gameplay-scenarios.md), [Current VR gameplay and UI inventory](02-current-vr-inventory.md)

## Question

For the agreed scenarios, which locomotion, turning, head-position tracking and gameplay comfort behaviors must V1 support, and which can wait? Identify the functional behavior expected from each without assuming a specific rendering design.

## Answer
## Decision
V1 locomotion is standing-only and supports room-scale walking and joystick locomotion concurrently. No teleport locomotion is required. Keep remappable controller-button/joystick controls for jump, sprint and sneak; they remain usable at the same time as physical movement. Physical crouching also activates sneak. Sneak stays active while either the player remains physically crouched or the sneak button remains held, and ends only when both conditions are released. Physical body/head orientation determines facing, with remappable snap turning or smooth joystick turning also available.

This selects translational room-scale head movement rather than the glossary's Rotation-only Head Tracking behavior. It makes no claim to support seated play. It does not choose implementation details such as tracking-origin calibration or collision handling.

This behavior refines the earlier V1 scenario decision: room-scale movement is combined with, not substituted for, joystick/button locomotion. Jump and sprint remain button actions; teleport and seated mode are not V1 requirements. Existing research on pose/locomotion approaches is at `artifacts/research/vr-controls-library-survey.md`; no algorithm, threshold, or implementation is selected here. The next relevant decision is `V1 gameplay input and interaction` for remaining gameplay controls/aiming/selection; menu/dialog and HUD decisions remain separate.

No new tickets, dependencies, fog graduations, invalidations, or existing-ticket out-of-scope changes are proposed. No code, game, build, or tests were run.

User input: No need to implement teleport locomotion, joystick movement with jump, sprint, sneak, etc. with buttons, and roomscale movement (with automatic sneak when crouching physically) should be enough
