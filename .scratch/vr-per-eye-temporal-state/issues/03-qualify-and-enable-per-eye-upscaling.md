# 03: Qualify and enable per-eye upscaling

**What to build:** Give VR players temporal upscaling only where a pinned integration can process each eye independently and deliver correct stereo output to a real OpenXR headset.

**Blocked by:** 02: Fall back as a stereo pair

**Status:** ready-for-agent

- [ ] Determine which pinned upscalers can run with independent eye contexts and matching per-eye scene, depth, motion, jitter, and output dimensions. Do not treat successful desktop or single-context evaluation as stereo support.
- [ ] Enable only providers verified to deliver correct paired output on a real OpenXR headset. Verify normal motion, history resets, and consistent fallback at the stereo-pair seam; simulated output and desktop mirrors do not qualify a provider.
- [ ] For real-headset checks, use the full Windows package workflow, approved scripted build swap, and normal client and profile with `foggy village story`. Obtain required approval before launching or changing settings.
- [ ] Record the qualification outcome. Leave providers without qualifying evidence disabled, including when no candidate qualifies; the stereo-wide fallback remains usable.
