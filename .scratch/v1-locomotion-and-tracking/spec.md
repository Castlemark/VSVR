# V1 locomotion and tracking

Status: ready-for-agent

## Problem Statement

OpenXR reports my headset pose and controller actions, but I can't yet walk around the world with my feet and joystick together. I need to peek without taking a step, finish walking upright, and recover from tracking loss without jumping to a new location.

## Solution

Support standing single-player VR with simultaneous Room-scale Movement and joystick travel. Track the view directly, estimate when the body should follow, and keep stock physics in charge of travel. Support physical crouching, held sneak and short, interpolated snap turns.

## User Stories

1. As a player, I want to walk and use the stick together, so that I can cross long distances without changing modes.
2. As a player, I want to lean and hold still, so that I can peek without drifting.
3. As a player, I want my body to catch up after a step, so that I finish walking upright.
4. As a player, I want to walk with my hands still, so that holding an item does not interfere with movement.
5. As a player, I want to tune Lean Distance, so that small movements feel natural.
6. As a player, I want forward to follow my movement controller by default, so that I can look elsewhere.
7. As a player, I want to choose Player Facing instead, so that moving my hand need not steer me.
8. As a player, I want a stable heading when my controller points down, so that I don't suddenly change direction.
9. As a player, I want to turn physically or use a remapped control, so that I can play in limited space.
10. As a player, I want one visible turn per stick push, so that holding the stick does not spin me.
11. As a player, I want remappable jump and sprint buttons, so that I can use them while walking.
12. As a player, I want standing height estimated automatically, so that I can start without calibration prompts.
13. As a player, I want adjustable crouch thresholds, so that I can sneak comfortably without flicker.
14. As a player, I want crouching or holding sneak to work independently, so that releasing one does not cancel the other.
15. As a player, I want the view and shaded border to reflect actual sneak while retaining one-to-one head movement.
16. As a player, I want my view to follow the ground and my posture, so that stairs preserve my standing or crouching height.
17. As a player, I want physical travel while swimming but not climbing, so that a step cannot pull me off a ladder.
18. As a player, I want to move with an active-world dialog open, so that I can reposition without closing it.
19. As a player, I want to peek through openings but not solid blocks, so that walls still obstruct vision.
20. As a player, I want working controls to remain available during partial tracking loss, so that I can continue playing.
21. As a player, I want VR movement suspended when I cannot look around, so that I don't move blindly.
22. As a player, I want tracking recovery to discard missed steps, so that my position does not jump.

## Implementation Decisions

- Use the game input bridge's coherent OpenXR samples and Controller Layout. Respect action ownership, cancellation and remapping. Keep game physics and locomotion state outside the renderer.
- Estimate a head pivot and use adaptive step detection with sustained physical travel and distinct start/stop criteria. Do not count joystick travel as steps or smooth the tracked viewpoint to match body estimates.
- Keep feet planted within Lean Distance. Follow excess displacement subject to collision. Reduce the allowance toward zero during walking and restore it around the new stance when stopped. Provide a temporary 0-40 cm slider in 1 cm steps, initially 20 cm. Remove it after tuning.
- Default to horizontal Controller Facing from the movement controller, independent of Primary Hand. Retain the last reliable heading if orientation is lost or vertical; use Player Facing if none exists. Stop stick travel if its input is lost. Brief glances need not change Player Facing.
- **Snap only** supersedes the earlier smooth-turn option. Interpolate 45 degrees over 100 ms around the current head; require stick centering before another turn. Normal collision can shift the view, and body movement can take the player over a ledge.
- Estimate the highest stable headset height afresh each session. Ignore brief peaks and never lower the estimate during a sustained crouch. Starting crouched may delay physical sneak until first standing. Enter at a 20 cm drop and release within 10 cm of standing; expose both settings.
- Shade the border when the game accepts sneak. Start at stock sneak eye height, track subsequent vertical head motion one-to-one and restore current tracked height on exit. Jump is button-only. Preserve physical height relative to changing ground elevation.
- Keep physical travel during swimming and active-world dialogs. Respect pause and dialog input ownership. Allow looking and leaning while climbing; use stock climb controls and discard physical displacement on exit.
- Check each eye and the estimated torso separately. Never push back for penetration. Mask only pixels whose rays clip solid block shapes before the near plane. An eye inside or across a solid barrier stays blocked until withdrawal or clearance, independently of the other eye. Torso overlap alone must not obscure the view. Preserve stock hit detection.
- If headset position is lost, suspend physical travel but retain valid orientation and controls. If headset orientation is lost, fade to black and suspend VR movement. On recovery, use the current position as the new reference without replaying missed travel.

## Testing Decisions

Use **one primary automated boundary: game input through applied locomotion and view feedback**. Extend the existing game input bridge approach from `InputArbitrationTests`. Supply timed tracking and action sequences with controlled world conditions. Observe body travel, facing, view position, stock actions, shading and fade. Do not assert detector internals.

- At 20 cm Lean Distance, a 10 cm lean held for 10 seconds causes no travel. A recognized 60 cm step in open space ends near 60 cm, not 40 cm.
- Cover combined travel, heading fallback, remapping, held turns, blocked turns, ledges, stairs, both sneak release orders, swimming, climbing, dialogs, thin barriers and tracking recovery.
- Defer automated tests until renderer, SDL and provider integration is complete. Later headset checks should measure drift, residual lean, response time and CPU cost during slow steps, sideways steps, fast bends and crouch-walking. Simulated frames cannot establish comfort.

## Out of Scope

Continuous smooth turning, teleportation, seated play, physical jump activation, neural networks, extra trackers, multiplayer, pose-aware damage, world targeting and broader UI work.

Avatar animation, including arm and hand mirroring, belongs to the later V1 Local avatar pose workflow.

## Further Notes

Follow the [feature references](references.md), [glossary](../../GLOSSARY.md), [Wayfinder sequence](../v1-gameplay-ui/issues/08-implementation-sequence.md) and [shared input foundation](../v1-openxr-input-tracking/spec.md). Detector thresholds and final Lean Distance require headset tuning. Published walking results do not establish accuracy for distinguishing one step from a lean.
