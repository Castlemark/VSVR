# 05: Validate the complete HUD in the headset

**What to build:** Verify the combined Gameplay HUD on the target headset and tune the starting layout only if needed for a comfortable, readable downward glance.

**Blocked by:** 02: Show survival meters with shallow stereo relief; 03: Give hotbar items stationary 3D depth; 04: Preserve HUD visibility and dialog priority.

**Status:** claimed

- [x] Obtain approval before deployment and headset validation. Use the normal Vintage Story installation and existing profile, following the full build and scripted installation workflow.
- [ ] Confirm that a downward glance is enough to read the hotbar, active slot, counts and survival meters without crowding the main view.
- [ ] Confirm that head-only movement does not drag the HUD, character turns carry it around, and nearby terrain does not cover it.
- [ ] Confirm that the HUD stays visible and display-only beside item dialogs, yields visually to overlapping dialogs, and disappears during Pause and when leaving gameplay.
- [ ] If layout tuning is needed, recheck comfort and the affected simulated stereo checks with the tuned layout. A simulated pass alone does not count as headset acceptance.

## Result

The approved scripted swap installed the fully built and simulated-verified Windows candidate `9759f33` into the normal installation. Backup: `artifacts/hotbar-headset-deploy-backup` in the main checkout. The game was not launched by the agent. Physical headset results are pending from the user; no layout tuning has been accepted.

Headset feedback requested a bigger, closer HUD and user-adjustable sliders. Candidate `bca48e1` supersedes `9759f33`: defaults are 74 cm wide and 85 cm away, adjustable under VR > Gameplay HUD. The full Windows build and all four simulated stereo scenarios passed, including changes in projected width and disparity. The approved scripted swap installed this candidate without launching the game. Backup: `artifacts/hotbar-sliders-deploy-backup` in the main checkout. Physical acceptance of the tuned layout is pending.
