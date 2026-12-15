# 09: Investigate the alternating eye obstruction at world startup

**Status:** resolved

**What to build:** Identify why dark geometry obscures one eye in the first submitted world pairs. Correct the cause without hiding legitimate eye-local geometry or breaking temporal recovery.

**Blocked by:** None

## Reproduction

Use the normal installed client and an approved fresh copy of the pinned disposable world. Capture the first eight simulated stereo pairs with `VULKANSTORY_STEREO_TEMPORAL_CAPTURE=1`. Compare equal 1440x1600 eyes against a 1536x1472 right eye, which forces full replay. Inspect the individual eyes, not the desktop mirror.

On `0c680de`, the right eye was largely obscured on pair 1 and the left eye partly obscured on pair 2. Both were clear by pair 4. The obstruction also occurred with full replay and with TAA off. It was not reported during physical headset use.

Local evidence: `artifacts\t08-diag\motion\sequence.png`, `artifacts\verify08-unequalTaa\replay-eyes.png` and the original per-eye PNGs and submission receipts in `artifacts\verify08-unequal` and `artifacts\verify08-unequalTaa`. See [ticket 08](08-headset-verification.md) for the capture harness limitation.

- [x] Identify the first draw or composition step responsible and distinguish a renderer defect from expected scene geometry.
- [x] Verify the first submitted pairs at both extents with and without TAA. Preserve genuine one-eye visibility and independent motion histories.
- [x] Confirm a dropped eye still withholds the pair and resets both histories on recovery.

## Comments

The stock player renderer selected third person before its base callback could bind the player, which depended on mesh availability. The batched player body (`entityTex`, program 75 in the diagnostic run) appeared around the camera in exactly the affected views. Suppressing player draws removed the obstruction. The production fix binds only the current local player before stock mode selection during XR rendering. It does not suppress draws or change visibility.

`artifacts\t09-fix\eyes.png` shows pairs 0, 1, 2 and 4 for equal and unequal eyes, spatial then TAA. On the pinned world, sample a 40 by 25 grid at (x/41, y/36), starting at 1, with brightness below 0.18. Pair 1 right fell from 995-997 dark samples to 89-94; pair 2 left from 285-291 to 99-103. Both eyes show terrain and first-person hands appear without the body. Pair 0 still shows a dark left view and sky on the right, including in the player-suppressed control. This separate loading mismatch is not fixed here.

All four runs withheld pair 5 and resumed on 6. Both TAA runs reset separate histories on 6 and reused each eye's own output on 7 with valid motion. These are individual capture checks, not a pass of the staged-mod harness. No physical headset run. The fully packaged fix was left installed with the previous build backed up.
