# V1 locomotion and tracking: decisions and references

Use these sections as references for the spec and tickets, not as a backlog. This is group 2 in the [Wayfinder sequence](../v1-gameplay-ui/issues/08-implementation-sequence.md). Start with the [locomotion decision](../v1-gameplay-ui/issues/03-locomotion-and-tracking.md), [input foundation](../v1-openxr-input-tracking/spec.md), [stock commands](../../src/Shared/VrCommands.cs) and [glossary](../../GLOSSARY.md). The older rotation-only target does not apply to active gameplay.

## Physical movement and leaning

**Agreed:** Use a head pivot, adaptive step detection and procedural body following. This avoids adding a neural runtime to the frame loop. No extra trackers. Keep the tracked viewpoint independent of body smoothing. Combine physical and stick travel, but use only physical tracking to detect steps.

- While planted, allow a configurable Lean Distance. Holding a lean inside it must not gradually move the feet. Beyond it the body follows excess displacement, subject to stock collision.
- Use sustained horizontal travel and evidence of steps to recognize walking without requiring arm swing. Reduce the effective Lean Distance toward zero during walking. After stopping upright, settle under the head where space permits and restore the allowance around the new stance. Use distinct start and stop criteria to prevent rapid switching.
- Use a temporary Lean Distance slider: 0-40 cm in 1 cm steps, initially 20 cm. Remove it once headset tuning establishes a reliable value. At 20 cm, a planted 10 cm lean should move the body 0 cm even after 10 seconds. A recognized 60 cm step and upright stop in open space should move it about 60 cm, not 40 cm. Stick travel alone must preserve a deliberate lean.

### Travel in different gameplay states

- Jump is button-only. Physical jumping does not trigger a game jump. On stairs and blocks, follow the player's elevation while preserving actual head height relative to their footing: normal when standing, lower when crouching.
- Physical travel continues while swimming, but not while climbing. Use stock controls to climb. Keep looking and leaning available; when climbing ends, resume from the current physical stance without applying steps taken while climbing.
- Physical travel continues with an inventory or dialog open while the world is active. This does not override dialog ownership of buttons and sticks or unpause a paused world.

### Tracking loss

- If headset position is unavailable but orientation remains valid, stop physical travel. Keep looking around and using valid controls, including joystick movement. If orientation is unavailable, fade to black and suspend VR movement until orientation returns.
- On position recovery, treat the first valid position as a new physical reference, not a step. Resume at the current in-game position, including any joystick travel during the gap. Never replay missing physical displacement.

**Evidence and limits:**

- [Vivecraft head pivot](https://github.com/Vivecraft/VivecraftMod/blob/64ab33eb730962d7764000c49250c174742ffed6/common/src/main/java/org/vivecraft/client_vr/VRData.java) rotates an offset below and behind the eyes. [Godot XR Tools](https://github.com/GodotVR/godot-xr-tools/blob/master/addons/godot-xr-tools/player/player_body.gd#L933-L945) offsets the collider behind the eyes. Both reduce apparent travel from head rotation; neither measures foot contact.
- [Caserman et al., 2016](https://doi.org/10.1109/SMC.2016.7844777) and the [2020 treadmill study](https://www.frontiersin.org/journals/robotics-and-ai/articles/10.3389/frobt.2020.00020/full) describe adaptive peak detection. The latter reports position, velocity, acceleration and filtered signals weighted 70/10/10/10. Position detected over 90% of steps in most trials. This is **not** accuracy for distinguishing one step from a lean. Neither weights nor thresholds are requirements.
- [OpenXR space velocity](https://registry.khronos.org/OpenXR/specs/1.1/man/html/XrSpaceVelocity.html) has separate validity flags for linear and angular velocity, not a raw acceleration feed. [One Euro Filter](https://gery.casiez.net/1euro/) is an optional way to smooth noisy estimates while reducing lag at speed, not a step detector.
- [Leaning as a travel input](https://doi.org/10.1109/TVCG.2023.3275111) is a different problem. Do not turn a held lean into continuous travel.

## Facing, turning and crouch

**Agreed:** Standing single-player. Default joystick forward to Controller Facing on the controller supplying movement, independent of Primary Hand. Offer Player Facing instead. If the controller points vertically or loses orientation, retain its last reliable horizontal heading; use Player Facing if none exists. Stop joystick travel if stick input is lost. A glance need not steer the body. Keep turning, jump, sprint and held sneak remappable.

- **Snap turns only**, superseding the Wayfinder option for continuous smooth turning. Interpolate each 45-degree turn over 0.1 seconds. Turn once per stick deflection; require return to center before another turn. Pivot around the current head position. Apply normal physics to body travel: a blocked turn can shift the view, and turning while leaning near an edge can cause a fall. No special ledge protection.
- Estimate standing height automatically each VR session from the highest stable headset height. Ignore brief peaks and do not lower the estimate during a sustained crouch. No prompt or saved height. Starting crouched can delay physical sneak until first standing upright; button sneak remains available.
- Provide separate tuning settings for physical sneak: enter at a 20 cm drop and release when back within 10 cm of standing height. Physical crouch OR held sneak requests sneak; both must clear before it ends. Shade the border on actual game sneak. The headset decision supersedes the original button-height rule: start at stock sneak eye height for either source. Count only vertical motion after entry, without re-anchoring when sources overlap. Restore current tracked height on exit.

- [Vivecraft body yaw](https://github.com/Vivecraft/VivecraftMod/blob/64ab33eb730962d7764000c49250c174742ffed6/common/src/main/java/org/vivecraft/client_vr/VRData.java) uses head direction and hand positions relative to the head when both track. This is distinct from the pointing direction used for Controller Facing.
- [Godot room-scale guide](https://docs.godotengine.org/en/stable/tutorials/xr/xr_room_scale.html) explains why collisions and turns around the tracking origin are wrong after a physical step. [Unity locomotion](https://docs.unity3d.com/Packages/com.unity.xr.interaction.toolkit@7.0/manual/locomotion.html) separates body estimation from movement constraints.
- [Vivecraft SneakTracker](https://github.com/Vivecraft/VivecraftMod/blob/64ab33eb730962d7764000c49250c174742ffed6/common/src/main/java/org/vivecraft/client_vr/gameplay/trackers/SneakTracker.java) compares pivot height to calibrated standing height. Its [room movement](https://github.com/Vivecraft/VivecraftMod/blob/64ab33eb730962d7764000c49250c174742ffed6/common/src/main/java/org/vivecraft/client_vr/gameplay/VRPlayer.java#L455-L580) suppresses travel during sneak; do not copy that restriction into concurrent movement.

## World collision and visibility

**Agreed:** Keep stock movement physics and incoming hit detection. Check the head and estimated torso against solid block shapes separately. No pushback, including at ledges. For block collisions, fade to black on head penetration only. A torso overlap alone does not obscure the view. If the head crosses a solid barrier, remain black on the far side until the player withdraws or the obstruction clears. Allow peeking over low walls and through actual openings. This replaces the earlier pushback proposal.

- Vintage Story 1.22.7 [terrain movement](https://github.com/anegostudios/vsapi/blob/63d33f70018c606fb0f70ead900fe90625fbd7b2/Math/CollisionTester.cs#L49-L63) uses the entity box; [IsColliding](https://github.com/anegostudios/vsapi/blob/63d33f70018c606fb0f70ead900fe90625fbd7b2/Math/CollisionTester.cs#L245) accepts a separate box. Endpoint checks alone can miss a thin barrier between samples. See [door shapes](https://github.com/anegostudios/vssurvivalmod/blob/master/BlockBehavior/BehaviorDoor.cs) and [chiseled shapes](https://github.com/anegostudios/vssurvivalmod/blob/master/Systems/Microblock/BlockMicroBlock.cs).
- [Collision and selection boxes](https://github.com/anegostudios/vsapi/blob/63d33f70018c606fb0f70ead900fe90625fbd7b2/Common/Entity/Entity.cs#L195-L215) serve multiple purposes. Official [projectile](https://github.com/anegostudios/vsessentialsmod/blob/81c063ad7237bf743cd816451a5473061cbc09d8/Entities/EntityProjectileBase.cs), [stone](https://github.com/anegostudios/vssurvivalmod/blob/7870ec0f3ec68da3c6ebfc4024612bfc02260e0a/Entities/EntityBluntProjectile.cs) and [melee](https://github.com/anegostudios/vsessentialsmod/blob/81c063ad7237bf743cd816451a5473061cbc09d8/Entity/AI/AiTaskBaseTargetable.cs) examples use different checks. These content snapshots are not verified against the installed version. Do not change damage or prepare hooks for pose-aware hits.

## Later avatar work and rejected alternatives

[Wayfinder map](../v1-gameplay-ui/map.md): local avatar animation follows world actions. [Lee et al.](https://doi.org/10.1109/ACCESS.2025.3565232) describe geometric torso bending (abstract only). [Godot XR Avatar](https://github.com/msub2/Godot-XR-Avatar/blob/main/addons/godot-xr-avatar/scripts/automated_avatar.gd) animates feet from velocity. [Epic's position-based IK](https://dev.epicgames.com/documentation/unreal-engine/control-rig-full-body-ik-in-unreal-engine) can constrain joints. None establishes real foot contact for gameplay.

Neural approaches are excluded, not dependencies. [AvatarPoser](https://arxiv.org/abs/2207.13784) has [MIT code](https://github.com/eth-siplab/AvatarPoser), [weights](https://github.com/eth-siplab/AvatarPoser/releases/tag/v1.0) and separate [body asset terms](https://mano.is.tue.mpg.de/license.html). [AGRoL](https://arxiv.org/abs/2304.08577) has [non-commercial code](https://github.com/facebookresearch/AGRoL) and [weights](https://github.com/facebookresearch/AGRoL/releases/tag/v0), but sequence throughput is not live latency. [SSD-Poser](https://arxiv.org/abs/2504.18332) lacks a verified public implementation and weights. None demonstrates reliable isolated-step versus lean classification.

## Headset tuning and proposed checks

Step detection thresholds and the eventual fixed Lean Distance need headset tuning. The initial settings above are decisions, not measured results.

Compare planted peeks, fast bends, single slow or sideways steps, walking without arm swing, crouch-walking and stopping upright. Measure unintended travel, residual lean, response delay and CPU cost. Repeat with stick input, turns away from room center, tracking interruption and both sneak release orders. Check low walls, openings, thin partitions and opening a door while faded. These are proposed checks, not results.
