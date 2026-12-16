# 08: Enable only verified providers

**What to build:** Let players use the desktop choice in VR only when that provider has passed independent-context and real-headset checks.

**Blocked by:** 03, 04, 05, 06, 07

**Status:** claimed

- [x] Account for all four evaluations. Keep failed or unverified candidates disabled with reasons. Require at least one pass for release; otherwise leave all disabled and report release blocked. Frame-time improvement is not a gate.
- [ ] Verify normal selection honors all supported quality modes of each passing provider without separate mode approval. Confirm actual world reconstruction, full-resolution interface composition and no frame generation.
- [ ] Check normal selection and stereo fault captures together: unavailable or failed choices recover to native as a pair with a logged reason, no provider substitution and unchanged desktop settings.

## Comments

The player confirmed DLSS SR, FSR 3.1, FSR 4 and XeSS on the headset. Normal selection now uses the saved Image choice and quality. The stereo tests covered all listed quality choices, Off and diagnostic overrides. Existing `mv2-asym-*` and `mv2-failure` captures passed the SDK, UI and recovery checks. These used controlled selection. A live launch of `artifacts/vr-qualified1` without trial overrides is still needed to verify the integrated saved-settings path.
