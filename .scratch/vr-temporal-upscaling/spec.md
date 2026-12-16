# VR temporal upscaling

Status: resolved

## Problem Statement

Drawing the world at full resolution twice can make it harder to deliver fresh frames to the headset. Players want to reduce that work without losing stable depth or sharp text. An upscaler that works on a monitor may mix the two eyes' histories or fail halfway through a stereo pair.

## Solution

Use the player's desktop upscaler and quality choice when the provider has passed VR validation and is available. Draw each eye's world at a smaller Internal Eye Size, reconstruct it to that eye's Recommended Eye Size, then draw the interface at full resolution. If either eye cannot use the provider, return both to native resolution without changing desktop settings.

## User Stories

1. As a player, I want VR to follow my desktop upscaler, so that I only configure it once.
2. As a player, I want every supported quality mode of a verified provider, so that I can choose my own balance of detail and speed.
3. As a player, I want native rendering when upscaling is off, so that I can compare image quality.
4. As a player, I want fewer world pixels drawn per eye, so that the GPU has less shading work.
5. As a player, I want each eye's exact output size, so that neither view is stretched to match the other.
6. As a player, I want each eye to use only its own history, so that nearby objects keep their depth as I move.
7. As a player, I want old images discarded after a scene or settings change, so that they do not appear in the new view.
8. As a player, I want sharp menus, chat, pointers and crosshairs, so that I can read and aim accurately.
9. As a player, I want both eyes to fall back together, so that a failure never leaves me with mismatched views.
10. As a player, I want my desktop choice preserved after fallback, so that VR does not change monitor rendering.
11. As a player, I want the fallback reason logged, so that I can tell why upscaling is inactive.
12. As a tester, I want separate results for each provider, so that one success cannot qualify another.
13. As a tester, I want comparable frame times, so that I can judge the actual benefit.

## Implementation Decisions

- Extend the existing stereo render session and provider selection. Choose once per pair, using the same world state and predicted display time with distinct eye projections.
- Derive Internal Eye Size per eye from the selected quality and its Recommended Eye Size. Preserve unequal output dimensions. Only reconstructed world imagery may depart from V1's native rendering rule. Compose the Gameplay HUD, Menu Pointer and panels afterward.
- Require independent provider contexts and Eye Temporal State. Each eye uses its own color, depth, motion and history. Jitter phase may match. Reset incompatible history on session, world, projection, size, provider or quality changes. Never reuse a rejected pair's history.
- Evaluate DLSS Super Resolution, FSR 3.1, FSR 4 and XeSS separately. Require independent contexts and correct real-headset output before normal use. Qualify providers, not individual quality modes. Record each result and any reason for disabling it. At least one must pass for release.
- If unavailable before drawing, render both eyes natively. If failure occurs after drawing starts and a coherent native pair is unavailable, discard the pair and render the next pair natively. Do not advance the world twice, submit mixed output, substitute another provider or rewrite settings. Log the cause.
- Keep frame generation off in VR regardless of desktop settings.

## Testing Decisions

- **Automated:** Extend the existing headless stereo temporal capture and fault scenarios at the stereo submission boundary. Check observable eye images, dimensions, selected mode, history continuity, submission decisions and fallback diagnostics rather than private calls. Cover unequal eye sizes, distinct motion, quality changes, resets, provider unavailability and a right-eye failure after left-eye success. Verify native recovery and unchanged settings. Simulated failures cannot qualify a provider.
- **Real headset:** For each candidate that supports independent contexts, compare actual reconstruction against native rendering in **disposable world save** on a real OpenXR headset. Confirm reduced internal dimensions and the active provider so fallback cannot count as success. Turn the head, move past nearby objects and open menus. Require correct eye order, stable depth, sharp interface elements and no cross-eye imagery or distracting trails.
- Record provider, quality, headset/runtime, GPU, observed results and comparable native versus reconstructed frame times. A speed gain is not required.

## Out of Scope

VR-specific settings, per-mode approval, automatic provider substitution, upscaling the interface, simple image stretching and VR frame generation.

## Further Notes

DLSS Super Resolution, FSR 3.1, FSR 4 and XeSS passed provider qualification. [Saved-settings verification](issues/08-verified-providers.md) covers all supported modes, including Native AA at the Recommended Eye Size. Qualification does not guarantee a speed gain or availability on every device.
