# 01: Honor desktop selection safely

**What to build:** Follow the desktop provider and quality choice once per stereo pair without exposing unverified providers to players.

**Blocked by:** None (can start immediately)

**Status:** resolved

- [x] Headless stereo capture shows both eyes at their own Recommended Eye Size with upscaling off, unverified or unavailable before drawing.
- [x] Log why a requested provider was declined. Do not substitute another provider, add VR settings or change desktop choices.
- [x] Verify VR frame generation stays off even when enabled on desktop.

## Comments

Normal client, approved disposable world: eight attempts each with off, unverified FSR 3.1 and simulated unavailability. Selection checks passed with FSR frame generation requested. Evidence: artifacts/runs/sr01-{off,normal,upscaler-unavailable}.
