# V1 local avatar pose from headset and controllers
Type: grilling
Status: resolved
Blocked by: 3, 4

## Question
Given the V1 locomotion decision (standing room-scale and joystick locomotion concurrently) and no requirement for separate body/leg trackers, how should the local avatar's arm poses, torso, facing, root/position, and lower-body or walk animation be inferred from headset and both controller poses? Define expected visible behavior and important edge cases such as turning in place, reaching, crouching, mixed room-scale/joystick movement, and controller tracking loss; do not choose implementation algorithms until the behavior is clear.

## Answer
## Decision
The local player avatar in V1 follows the headset and tracked controller poses: show a head following HMD pose and both arms/hands following their corresponding controllers with plausible shoulder/elbow articulation and bounded reach. Mirror tracked-controller gestures such as mining/attack swings. Keep the torso/root grounded to the game character and orient body yaw to the agreed player-facing direction, not every small head glance. Combined room-scale and joystick locomotion move the avatar root; walking animation reflects actual travel, not controller swinging alone. Physical crouching lowers the avatar's head/torso and uses a crouched/low posture alongside the agreed sneak activation.

When controller tracking is partially or fully lost, retain valid tracked parts; do not apply invalid poses or freeze/hide the whole avatar. Return the affected arm smoothly to a neutral/stock-animation fallback and resume tracking without snapping the full avatar. Show the avatar in active-world gameplay and in-world dialogs while the world remains active; for paused panels and no-world front-end menus, show the tracked controller models and pointer as decided in `V1 menus and dialogs`. This requirement is for the local player only; multiplayer pose streaming remains out of scope.

This specifies observable behavior, not an IK, filtering, calibration, or animation algorithm. The source-backed algorithm survey remains at `artifacts/research/vr-controls-library-survey.md`; no algorithm was selected by this ticket. No new tickets, dependencies, fog graduations, invalidations, or existing-ticket out-of-scope changes are proposed. No code, game, build, or tests were run.
