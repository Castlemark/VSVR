# 03: Submit stereo world depth

**What to build:** Supply SteamVR with depth matching each visible world view in Half-Rate Rendering, even when actual pacing misses the target.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] On a supported runtime, capture XR_KHR_composition_layer_depth at the outgoing OpenXR boundary. Verify each eye's final color rectangle, array index, projection and depth encoding, including unequal eye extents.
- [ ] Simulated stereo scenes with distinct near and far geometry verify eye pairing. Never reuse stale depth, swap eyes or submit world depth for a view whose visible surfaces it does not represent.
- [ ] Missing support or invalid depth preserves valid stereo color, omits affected inputs and dependent metadata, and reports the limitation. Verify discarded frames, session restart and unchanged Native submission.
