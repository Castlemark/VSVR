# 09: Investigate the alternating eye obstruction at world startup

**Status:** needs-triage

**What to build:** Identify why dark geometry obscures one eye in the first submitted world pairs. Correct the cause without hiding legitimate eye-local geometry or breaking temporal recovery.

**Blocked by:** None

## Reproduction

Use the normal installed client and an approved fresh copy of the pinned disposable world. Capture the first eight simulated stereo pairs with `VULKANSTORY_STEREO_TEMPORAL_CAPTURE=1`. Compare equal 1440x1600 eyes against a 1536x1472 right eye, which forces full replay. Inspect the individual eyes, not the desktop mirror.

On `0c680de`, the right eye was largely obscured on pair 1 and the left eye partly obscured on pair 2. Both were clear by pair 4. The obstruction also occurred with full replay and with TAA off. It was not reported during physical headset use. The cause is unknown.

Local evidence: `artifacts\t08-diag\motion\sequence.png`, `artifacts\verify08-unequalTaa\replay-eyes.png` and the original per-eye PNGs and submission receipts in `artifacts\verify08-unequal` and `artifacts\verify08-unequalTaa`. See [ticket 08](08-headset-verification.md) for the capture harness limitation.

- [ ] Identify the first draw or composition step responsible and distinguish a renderer defect from expected scene geometry.
- [ ] Verify the first submitted pairs at both extents with and without TAA. Preserve genuine one-eye visibility and independent motion histories.
- [ ] Confirm a dropped eye still withholds the pair and resets both histories on recovery.
