# 01: Open standard dialogs automatically in the Dialog Workspace

**What to build:** Open Pause and nested settings as stereo In-game Dialog Panels through the same automatic path available to any standard stock or modded dialog. Use the Menu Pointer to hover and primary-click stock controls without registering individual dialogs.

**Blocked by:** None (can start immediately).

**Status:** implemented; passed the normal-profile stereo harness at 3504 x 3504 per eye.

- [ ] Discover standard interactive dialogs and capture all their GUI sections without per-dialog, composer, or button-list registration. Passive HUD and the front-end Menu Panel stay on their existing paths.
- [ ] Pause and nested settings render clearly in both eyes. The ray and stock primary-click target agree, including at the edges of controls.
- [ ] The Dialog Workspace anchors in front of the player at 1 m when the first dialog opens. It stays put during head turns and when another dialog opens, and gets a fresh anchor after all dialogs close.
- [ ] A fixed VR layout canvas and shared physical scale preserve layout placement, relative sizes, and aspect ratios across desktop resizes and different headset render resolutions. Dialogs are not individually resized to fit.
- [ ] Test discovery, geometry, and input at the stock GUI dispatch or shared panel seam using representative dialogs or fixtures, without per-dialog integration.
