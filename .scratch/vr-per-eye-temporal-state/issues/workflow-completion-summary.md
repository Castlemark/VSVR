# VR per-eye temporal state

## Delivered

- **Built-in TAA:** Each eye uses its own history, motion vectors and applied jitter. Both share a jitter phase. Only complete, usable stereo pairs advance history; incomplete pairs reset both eyes and the phase.
- **Fallback:** Unavailable upscaling falls back to TAA for both eyes when possible, otherwise to non-temporal stereo. Saved desktop choices stay intact. No pinned vendor qualified for VR upscaling or frame generation, so both remain disabled in VR.
- **Performance and memory:** A compact per-eye resolve replaces multi-sample history transport. Matching-size output combines sharpening with presentation. The GPU memory budget counts shared raster targets once and histories separately per eye.

## Verification

- **Simulated stereo:** Earlier builds exercised equal and unequal eye sizes, asymmetric projections, motion, paired resets, incomplete frames and fallback.
- **Headset:** With TAA enabled on `fb55d26`, 69 active world timing blocks showed a median **9.544 ms GPU span** and **1.052 ms TAA resolve**. TAA was switched off afterward.
- **Review:** All three offline memory-budget tests passed. Re-review of `f50b666` found **no blocking findings**. Two framebuffer routing tests also failed on the pre-fix revision.

## Caveats

- **Deployment:** `fb55d26` remains installed. The budget fix in `f50b666` was not tested on the headset or under real GPU memory pressure.
- **Visual quality:** Timing does not establish that foliage ghosting is resolved. Final-build asymmetric reconstruction, moving-object quality, XR-session resets and desktop output remain incompletely verified.
