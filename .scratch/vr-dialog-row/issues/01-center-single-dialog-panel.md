# 01: Center a single In-game Dialog Panel

**What to build:** When Character or another standard in-game dialog opens alone in VR, place it directly ahead instead of using its desktop position. Keep the dialog's controls usable at the new position.

**Blocked by:** None (can start immediately).

**Status:** Implemented and integrated (`e9b9931`); simulated stereo passed.

- [ ] An eligible stock or modded dialog opens upright at eye height, one metre ahead in the player's current horizontal viewing direction. Pitch and roll do not affect placement. Head turns alone do not move the panel.
- [ ] Preserve the panel's authored size and aspect ratio at the shared physical scale. Move all sections of the same dialog together without clipping its edges or changing its internal layout.
- [ ] Both eyes show the same panel placement, and the Menu Pointer hits the visible stock controls. Title-bar dragging cannot move the VR panel, but in-panel drags and stock keyboard input still work.
- [ ] Verify a single centered panel and its pointer mapping in simulated stereo. Leave multi-dialog placement on the existing path until ticket 02. The front-end Menu Panel, passive HUD, and non-VR sessions are unchanged.
