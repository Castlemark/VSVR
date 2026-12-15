# 02: Fall back as a stereo pair

**What to build:** When a requested VR upscaler is unavailable or fails, keep both eyes in the same reconstruction mode without changing the saved desktop choices.

**Blocked by:** 01: Render stereo with per-eye TAA

**Status:** ready-for-agent

- [ ] A requested but unavailable upscaler selects built-in TAA for both eyes when both can use it, otherwise non-temporal stereo. If neither TAA nor an upscaler is requested, stereo stays non-temporal.
- [ ] If an active upscaler fails for either eye, never publish a mixed-mode pair or reuse either eye's incomplete temporal update. The next usable pair uses the same fallback in both eyes and restarts temporal continuity as appropriate.
- [ ] At the simulated stereo-pair seam, exercise the unavailable request and one-eye failure outcomes, using a narrow fault trigger if needed rather than enabling an unqualified provider.
- [ ] VR fallback leaves desktop settings and desktop mono behavior unchanged.
