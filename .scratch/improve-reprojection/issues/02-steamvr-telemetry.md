# 02: Measure SteamVR Motion Smoothing

**What to build:** Give testers a timed OpenXR benchmark report that separates SteamVR smoothing triggers from ordinary reprojection, even before Half-Rate Rendering is available.

**Blocked by:** None (can start immediately)

**Status:** claimed

Worktree: C:\Users\Marc\Git\VSVR-reproject-02

- [ ] Collect host evidence during the game measurement window without taking scene ownership. The proposed OpenVR background observer must verify game process attribution before accepting samples.
- [ ] Report support, enabled state, throttling, generic reprojections, drops and VRCompositor_ReprojectionMotion (0x08) triggers separately. Show triggered versus observed timing records, not a count of synthesized or wirelessly delivered frames.
- [ ] Deduplicate frame indices, flag gaps, separate focus changes and counter resets, and reject wrong-process totals. Keep game timing usable when collection fails; mark unreliable evidence unverified, not zero.
- [ ] Replay known samples covering enabled but inactive smoothing, genuine triggers, duplicate or missing records, process changes and unavailable telemetry.
