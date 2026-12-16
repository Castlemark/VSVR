# 08: Enable only verified providers

**What to build:** Let players use the desktop choice in VR only when that provider has passed independent-context and real-headset checks.

**Blocked by:** 03, 04, 05, 06, 07

**Status:** resolved

- [x] Account for all four evaluations. Keep failed or unverified candidates disabled with reasons. Require at least one pass for release; otherwise leave all disabled and report release blocked. Frame-time improvement is not a gate.
- [x] Verify normal selection honors all supported quality modes of each passing provider without separate mode approval. Confirm actual world reconstruction, full-resolution interface composition and no frame generation.
- [x] Check normal selection and stereo fault captures together: unavailable or failed choices recover to native as a pair with a logged reason, no provider substitution and unchanged desktop settings.

## Comments

The player confirmed all four providers on the headset. The installed `artifacts/vr-qualified1` build (`f8df333`) then passed simulated asymmetric stereo using saved Image settings without trial overrides. `artifacts/runs/qualified-*` covers Off and all 22 modes (5 each for DLSS SR, FSR 3.1 and FSR 4; 7 for XeSS). All 154 submitted SDK pairs shared terrain. Per-eye reconstruction and full-size UI checks passed. Native AA retained output dimensions. Desktop FSR frame generation produced zero generated presents in VR.

`qualified-fsr3_quality_missing` logged unavailability and stayed native. In `qualified-dlss_balanced_failure`, the trial checker expected an SDK submission at attempt 0, but saved selection started with native warmup. Direct assertions on all eight receipts and submitted images verified that the logged right-eye failure at attempt 1 withheld the pair and attempt 2 resumed native TAA with independent reset histories. No substitution, double world advance or saved choice change occurred. The earlier `mv2-failure` trial covers failure after a successful SDK pair. Original renderer settings were restored byte-for-byte.
