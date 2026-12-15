# 04: Qualify OpenXR frame generation

**What to build:** Keep frame generation off in VR unless a pinned provider can use independent eye contexts and present complete generated stereo pairs through a supported OpenXR path.

**Blocked by:** 01: Render stereo with per-eye TAA

**Status:** ready-for-agent

- [ ] Determine whether any pinned provider supports both independent eye contexts and presentation of complete generated stereo pairs to OpenXR. Existing desktop swapchain paths and paired mono contexts do not qualify.
- [ ] Enable only if correct generated-pair delivery is verified on a real OpenXR headset using the approved normal-client Windows workflow. A desktop mirror, simulated stereo, or PC submission count alone is not delivery evidence.
- [ ] Record the outcome and leave VR frame generation off if no provider qualifies or evidence is missing. In either outcome, preserve desktop frame generation and existing vendor latency pacing.
