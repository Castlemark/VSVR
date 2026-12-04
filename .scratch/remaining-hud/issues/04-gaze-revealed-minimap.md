# 04: Show the gaze-revealed minimap on the right

**What to build:** Show the stock minimap on a character-anchored VR surface to the right of the central aim area when the player glances at it.

**Blocked by:** None (can start immediately).

**Status:** resolved

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-remaining-hud-04`

- [ ] Retain stock minimap content, orientation, and visibility gates. Head-only turns do not move the panel with the headset; character turns carry it. Use existing panel thickness, protrusion, and recession settings.
- [ ] Reveal when valid eye gaze intersects the minimap or, without valid eye gaze, when headset direction intersects it. Fade in over 100 ms and complete the fade during the hold. After two continuous seconds looking away, fade out over 150 ms. Hotbar and minimap gaze areas operate independently.
- [ ] The full map replaces the minimap and remains interactive in the Dialog Workspace. Closing it restores minimap eligibility only if stock rules allow; gaze still gates display.
- [ ] The minimap can remain behind unrelated dialogs, cannot catch the Menu Pointer, and stays hidden during Pause, nested settings, loading, and the front end.
- [ ] Verify stock toggles, independent gaze and fallback timing, map transitions, panel depth, and dialog layering in final composed stereo output. Desktop and existing hotbar and survival behavior stay unchanged. Terrain relief is covered by ticket 05.
