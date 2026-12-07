# V1 gameplay input and interaction

Type: grilling
Status: resolved
Blocked by: [V1 single-player gameplay scenarios](01-v1-gameplay-scenarios.md), [Current VR gameplay and UI inventory](02-current-vr-inventory.md)

## Question

For the agreed scenarios, which input devices and gameplay actions must V1 support, and how should aiming, selecting and interacting with blocks, items and entities work? Decide the role of tracked controllers versus desktop or gamepad input, and note the relevant functional gaps.

## Answer
## Decision
For native VR gameplay interaction, the player can configure left- or right-hand primary-controller dominance. Target selection follows a controller-aligned reticle, independently of head gaze. A mining or attack swing and its remappable button alternative invoke the same stock primary action for the currently selected item. The target is captured when the swing begins; normal game target, reach, item-validity, mining-progress, cooldown, and combat rules remain authoritative. Do not require the rendered tool to physically collide with the target or introduce a separate VR-only action/damage system. For non-swing actions such as place/use/interact and secondary actions, point with the primary controller and use its trigger or the second trigger as applicable; physical contact/grabbing is not required. Gesture and button methods work concurrently, without a global mode switch. Keyboard/mouse and SDL gamepads remain optional input alternatives while OpenXR is active.

This applies the agreed stock-action scope from `V1 single-player gameplay scenarios`. Mod-added gameplay actions remain out of scope per `V1 mod-added gameplay action scope`; mod-provided UI remains for its separate decision. Detailed avatar-pose mapping is not part of this input decision and will be asked separately.

## Follow-up
Add the decision ticket `V1 local avatar pose from headset and controllers`, blocked by `V1 locomotion and tracking` and this ticket. It will decide how headset and controller poses drive the local avatar's arms, torso, facing, root/position and lower-body animation, given the standing room-scale plus joystick locomotion decision and no separate body/leg trackers. The earlier scenario settled only the high-level goal of inferring a plausible local pose; it did not settle the detailed mapping.

No existing tickets are invalidated or ruled out of scope by this answer. No game, build, or tests were run.

User input: VR controllers + VR actions (swing with a pickaxe to mine, with a sword to slash, etc.)
