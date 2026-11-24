# 03: Look around with Rotation-only Head Tracking

**What to build:** Let the player enter a world and look around naturally from the game camera anchor while preserving distinct eye viewpoints. Keep normal exit usable if tracking or the session is lost. Follow the [V1 specification](../../../docs/vulkanstory-vr-v1-spec.md).

**Blocked by:** [01: Establish the unchanged wireless VR baseline](./01-unchanged-wireless-vr-baseline.md).

**Status:** done

- [ ] Align initial valid heading with the game camera and verify yaw, pitch and roll in the headset. Leaning or stepping does not translate the camera anchor or remove stereo eye separation.
- [ ] Submit no stale world projection while orientation is invalid. Restore rendering without changing the heading reference when tracking recovers within the same session.
- [ ] On session loss allow normal exit and explicit restart, without requiring seamless reconnect, new recenter input, or VR controls.
