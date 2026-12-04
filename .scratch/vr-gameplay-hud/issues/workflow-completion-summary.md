# Add a stereo Gameplay HUD

## Delivered

- **Tracker:** All five numbered tickets are marked resolved. The [current spec](../spec.md) supersedes earlier ticket wording about raised artwork and a dedicated HUD depth attachment.
- **HUD:** A display-only curved stereo hotbar follows character facing, not head turns. Stock icons, counts, selection, and survival meters sit flush; only the backing has thickness. The distance slider runs from 10 to 80 cm (default 30 cm) without changing width, height, or curvature.
- **Visibility:** Stock hiding takes precedence. The HUD uses tracked eye gaze or falls back to headset direction, with a 100 ms fade-in, a two-second look-away hold, and a 150 ms fade-out. Terrain cannot cover the HUD, dialogs draw above it, and the HUD does not intercept the pointer. Inventory and desktop behavior are unchanged.
- **Local branch:** `hotbar-vr` at `359b38c` includes the rotational recenter fix, timestamp-based look-away timing, one prepared HUD frame shared by both eyes, and named hotbar and meter capture layers.

## Verified

- **Headset:** The user confirmed the full [headset checklist](05-headset-acceptance.md) on installed `7778593` with a saved 30 cm distance and later confirmed installed `8818542` worked as expected.
- **Latest build:** `359b38c` passed Windows packaging, all four simulated stereo routes (hotbar, survival meters, stock icons, and dialog priority), and the guarded desktop mouse-wheel selection check with OpenXR off. Receipts: `VulkanStoryVR-hotbar-04\artifacts\hud-prepared-clock-02`.

## Caveats

- **Open review findings:** After skipped frames, returning gaze can leave an in-progress fade-in short of full opacity. The normal-cadence test does not catch a fade that starts one frame before the hold ends.
- **Hardware limits:** `359b38c` was not installed or tested on a headset. Real eye tracking with foveation off remains unconfirmed.
- **Cleanup:** Four integrated ticket worktrees remain because Git refused ordinary removal with initialized SDK submodules. No removal was forced.
