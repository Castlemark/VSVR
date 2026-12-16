# VR temporal upscaling

**Status:** All eight [spec](../spec.md) tickets resolved. Re-review found no blockers.

## Delivered

- **Settings:** VR follows the desktop provider and quality selection. Frame generation stays off.
- **Rendering:** Compatible world draws use Multiview. Each eye has independent reconstruction and history at its own OpenXR output size. HUD, menus and pointers stay at full resolution.
- **Recovery:** If a provider is unavailable, both eyes render natively. If either eye fails mid-pair, the renderer logs the cause, discards the pair and renders the next pair natively with fresh histories. It never substitutes another provider or changes saved settings.

## Verified

- **Headset:** The player confirmed DLSS Super Resolution, FSR 3.1, FSR 4 and XeSS on SteamVR/OpenXR after fixes for horizon artifacts and black clouds.
- **Simulated stereo:** [Off and all 22 saved provider/quality combinations](08-verified-providers.md) passed with unequal eye sizes. All 154 submitted provider pairs shared terrain. UI remained full-size and no generated frames were presented.
- **Final fixes:** 30 targeted tests passed. Captures verified fallback diagnostics, first- and second-eye failure recovery, and normal DLSS Balanced rendering.

## Caveats

- **Coverage:** Headset approval was per provider, not per mode. The final recovery fix was verified in simulation, not on the headset.
- **Performance:** Native rendering was fastest in the recorded RTX 4080 runs. Builds differed, and submission rates do not measure headset refresh.
- **Dependency:** Independent DLSS views rely on an unpublished local ReScaleFrame patch (`ad547a9`).
