# 05: Validate the complete HUD in the headset

**What to build:** Verify the combined Gameplay HUD on the target headset and tune the starting layout only if needed for a comfortable, readable downward glance.

**Blocked by:** 02: Show survival meters with shallow stereo relief; 03: Give hotbar items stationary 3D depth; 04: Preserve HUD visibility and dialog priority.

**Status:** resolved

- [x] Obtain approval before deployment and headset validation. Use the normal Vintage Story installation and existing profile, following the full build and scripted installation workflow.
- [x] Confirm that a downward glance is enough to read the hotbar, active slot, counts and survival meters without crowding the main view.
- [x] Confirm that head-only movement does not drag the HUD, character turns carry it around, and nearby terrain does not cover it.
- [x] Confirm that the HUD stays visible and display-only beside item dialogs, yields visually to overlapping dialogs, and disappears during Pause and when leaving gameplay.
- [x] If layout tuning is needed, recheck comfort and the affected simulated stereo checks with the tuned layout. A simulated pass alone does not count as headset acceptance.

## Result

The approved scripted swap installed the fully built and simulated-verified Windows candidate `9759f33` into the normal installation. Backup: `artifacts/hotbar-headset-deploy-backup` in the main checkout. The game was not launched by the agent. Physical headset results are pending from the user; no layout tuning has been accepted.

Headset feedback requested a bigger, closer HUD and user-adjustable sliders. Candidate `bca48e1` supersedes `9759f33`: defaults are 74 cm wide and 85 cm away, adjustable under VR > Gameplay HUD. The full Windows build and all four simulated stereo scenarios passed, including changes in projected width and disparity. The approved scripted swap installed this candidate without launching the game. Backup: `artifacts/hotbar-sliders-deploy-backup` in the main checkout. Physical acceptance of the tuned layout is pending.

Headset acceptance is blocked: the user reported a cross-eyed sensation and headache when looking at the hotbar, but not with other VR dialogs. Actual slider values at the time of the report are unknown. The simulated OpenXR checks do not reproduce subjective discomfort; no cause or fix has been confirmed.

Offline projection check of the existing `ticket05-hud-sliders-08` receipts: the stock flat icon's measured horizontal disparity was 552.96 px versus 552.85 px predicted independently from the simulated eye separation, asymmetric FOVs, and default HUD placement. This corresponds to about 80 cm of forward depth, versus the Inventory panel's nominal 100 cm center depth. The sampled 3D item matched at about 73 cm of equivalent forward depth. These results do not rule out a real-runtime or pose-dependent problem. No renderer or installation changes were made.

The user retested in the headset and reported that the symptom persisted at both ends of the distance and size sliders. Moving or resizing the HUD alone has not resolved the defect. A downward-gaze comparison of both eyes against the Dialog Workspace at matched depth is still needed.

With Inventory and the hotbar visible together at a nominal 1 m, the user found Inventory easy to look at but not the hotbar. This is a same-scene control for nominal distance, not a match for the surface geometry or relief. For a centered downward glance, compare distance along the gaze direction rather than forward-axis depth alone.

The temporary simulated probe captured both 3504x3504 eyes with Inventory and the 1 m HUD visible, level and at 20 degrees down (with and without 8.6 degrees of roll), and with HUD relief on and off. Mutual feature matches in the expected disparity band showed no systematic HUD-only vertical offset. At 20 degrees down the HUD's median absolute vertical mismatch was under 0.1 px; its 95th percentile was 0.79 px with relief and 0.44 px without. With roll those 95th percentiles were 1.74 and 0.89 px. Inventory also showed feature-matching outliers. This probe cannot reproduce the headset discomfort or exclude real-runtime differences. No fix or deployment.

The paired fallback fix (`2ee34ae`) landed on `hotbar-vr`. The forced right-eye failure used to leave one raised icon and one stock icon. It now discards the stereo hotbar capture for that frame and uses the independent stock capture for both eyes. The forced-failure regression and all four normal HUD routes passed. Evidence in the ticket 04 checkout: `artifacts/ticket05-fallback-red-02` and `artifacts/ticket05-fallback-green-02`.

A separate, undeployed test package fixes HUD distance at 1 m, puts the meters on the hotbar plane, and uses stock icons in both eyes. It passed the dialog-priority checks and both test icons matched at 534.16 px disparity. Its stage, archives, source patch, and receipts are under `artifacts/ticket05-flat-hud-diagnostic-02` in the ticket 04 checkout. The diagnostic source patch was removed from the working tree and was not merged. An approved scripted installation would be needed before any headset comparison. The forced failure does not establish the cause of the headset symptoms.

The user approved installing the flat diagnostic. The scripted swap succeeded and the installed game adapter matches the staged diagnostic. Backup: `artifacts/hotbar-flat-diagnostic-deploy-backup` in the main checkout. No game launch or settings change; headset results are pending.

Headset result: the user reported that the flat 1 m diagnostic was no longer hard to look at. The earlier build was uncomfortable at the same nominal distance. This supports keeping the flat diagnostic as a comfort baseline, but does not isolate item relief, meter relief, or the paired fallback fix.

The user approved a curved HUD with a 10–80 cm distance range, vertical position control, and shared panel relief with 3D items, then requested no automatic close-range reductions. The resulting candidate `aed331a` is on `hotbar-vr`. Width, panel relief and item lift follow the configured values; the close HUD can extend beyond the field of view. Inventory keeps its existing clearance limit. Unsupported or invalid item stereo still uses stock artwork in both eyes.

The full Windows package and all four simulated routes passed (`artifacts/ticket05-curved-hud-unclamped-03` in the ticket 04 checkout). At 10 cm the clipped HUD still produced distinct eye artwork, and a supported item reached the stereo draw with panel recession set to zero.

The user approved installing the curved candidate. The scripted swap succeeded without launching the game or changing settings. The previous flat diagnostic is backed up at `artifacts\hotbar-unclamped-aed331a-deploy-backup` in the main checkout. Ticket 05 remains claimed pending headset acceptance.

The user superseded the 3D item and raised meter decisions: stock icons and meters sit on the same curved surface as the row. The row stays character-anchored and its fixed tilt faces the neutral eye midpoint at each vertical setting; it does not follow live head movement. Candidate `fde989d` landed on `hotbar-vr`. The full Windows package and all four simulated routes passed (`artifacts\ticket05-fixed-tilt-flat-06` in the ticket 04 checkout).

The approved scripted swap installed `fde989d` without launching the game or changing settings. The previous build is backed up at `artifacts\hotbar-fixed-tilt-fde989d-deploy-backup` in the main checkout. Ticket 05 remains claimed pending headset acceptance.

The user approved extending vertical position to 0–80 degrees while retaining the 20-degree default and existing saved values. Candidate `65ddb50` landed on `hotbar-vr`. The full package and all four simulated routes passed (`artifacts\ticket05-hud-drop-80` in the ticket 04 checkout). The approved scripted swap installed it without launching the game or changing settings. Rollback backup: `artifacts\hotbar-drop-80-65ddb50-deploy-backup` in the main checkout. Headset acceptance is pending.

The user asked to replace the placement sliders with the saved layout: 90 cm wide, 39 cm forward, and 59 degrees down. Candidate `d91b903` on `hotbar-vr` uses a 48.75 cm cylinder radius (20% less curvature) without moving the row center. Flat icons, flush meters, and fixed character-relative pitch are unchanged. The full package and all four simulated routes passed (`artifacts\ticket05-fixed-layout-01` in the ticket 04 checkout). The hotbar route checks the fixed layout in both eyes at a downward gaze; the existing behavior scenarios use their fixture framing. The new candidate has not been installed.

The user requested gaze-based visibility and chose tracked eye gaze with headset direction as the fallback. Candidate `f398b8f` on `hotbar-vr` fades the anchored row and meters in over 200 ms and out over 300 ms. Stock visibility rules, including immediate hiding in Pause, take precedence. The Windows package and all four simulated routes passed (`artifacts\ticket05-hud-gaze-02` in the ticket 04 checkout), including intermediate opacity in both eyes, complete hiding, and headset fallback at the fixed layout.

The approved scripted swap installed `f398b8f` without launching the game or changing settings. The previous build is backed up at `artifacts\hotbar-gaze-f398b8f-deploy-backup` in the main checkout. Ticket 05 remains claimed pending headset acceptance.

The user requested twice-as-fast fades and a two-second delay after looking away. Candidate `9f3e469` on `hotbar-vr` fades in over 100 ms and out over 150 ms after two continuous seconds looking away. Looking back restarts the delay; stock hiding rules still take precedence. The Windows package and all four simulated routes passed (`artifacts\ticket05-hud-gaze-timing-01` in the ticket 04 checkout), including unchanged brightness just before the delay elapsed and partial fade just after.

The approved scripted swap installed `9f3e469` without launching the game or changing settings. Rollback backup: `artifacts\hotbar-gaze-timing-9f3e469-deploy-backup` in the main checkout. Ticket 05 remains claimed pending headset acceptance.

The user reported that a quick look back after fade-out could leave the HUD partially visible. The simulated hotbar route reproduced this with one gaze hit followed by a miss: the two-second hold froze the incomplete fade-in. Candidate `242be3b` on `hotbar-vr` lets the fade-in finish during the hold. The regression failed before the fix and passed afterward; all four simulated routes passed in `artifacts\ticket05-hud-quick-return-green` in the ticket 04 checkout. The fix has not been installed.

The user clarified that the missing right wall is on the hotbar, not Inventory. The other reports are a lone health-bar left wall and walls on the backing but not the front layer of the hotbar panel overlapped by the stability gear. Source review: the HUD generates relief-transition walls at recessed crop edges even where thickness is zero. These walls sample the crop edge and may disappear where the texture is transparent. The hotbar row has one shared face and a thickness skirt, not a separately extruded front slab. The cause of the missing right wall is not yet confirmed. Proposed: diagnose that edge in the HUD mesh and final eye images, keep the meters and gear flush, and generate thickness walls only for the hotbar backing. Inventory is out of scope. No renderer changes or game run in this review.

The user approved the HUD-only fix. Candidate `1ea3f9c` on `hotbar-vr` uses face-only stock artwork for the row, meters, and gear, with separately rendered solid perimeter walls for the backing when thickness is enabled. The full Windows package and all four simulated routes passed (`artifacts\ticket05-hud-backing-walls-03` in the ticket 04 checkout). The fixed-layout comparison between 4 cm and zero thickness showed changes at both ends in both eyes. The candidate includes `242be3b`.

The approved scripted swap installed `1ea3f9c` without launching the game or changing settings. Rollback backup: `artifacts\hotbar-backing-walls-1ea3f9c-deploy-backup` in the main checkout. Ticket 05 remains claimed pending headset acceptance.

The user clarified that the restored distance slider is for the hotbar, not Inventory. Candidate `7778593` on `hotbar-vr` restores the 10–80 cm range with a 39 cm default. The vertical drop, width, and curvature are independent of distance; the panel still faces neutral eye level at each distance. The full Windows package and all four simulated routes passed (`artifacts\ticket05-hud-distance-restored-01` in the ticket 04 checkout). The hotbar route checked the same vertical offset and curvature at 39 and 80 cm.

The approved scripted swap installed `7778593` without launching the game or changing settings. Rollback backup: `artifacts\hotbar-distance-7778593-deploy-backup` in the main checkout. Ticket 05 remains claimed pending headset acceptance.

The user reported that the hotbar looked perfect at their current depth and asked to make it the default. The saved depth was 30 cm. Candidate `8a5d11e` sets the default to 30 cm without changing existing saved values, the 10–80 cm range, the vertical offset, or curvature. The Windows package and all four simulated routes passed (`artifacts\ticket05-hud-default-30` in the ticket 04 checkout). The candidate has not been installed.

The user explicitly confirmed that all listed headset checks work as expected on installed `7778593` with their saved 30 cm distance. This supersedes the earlier discomfort report for the accepted layout. It does not constitute a headset run of `8a5d11e` or a test of the unset-setting default. The headset checklist is complete; whole-spec review follow-up remains open.

## Whole-spec review

Reviewed `283a817...4991948` against the current spec. Standards findings: the harness help still describes superseded meter relief and item fallback checks, and unreachable 3D item replay remains wired into shared draw entry points. Spec findings: foveation currently gates the eye-gaze request; the HUD clears the existing eye depth instead of using its own attachment; the simulated fixed-layout route overrides the 30 cm default; and the automated routes do not directly verify desktop HUD presentation and interaction. These are review findings, not new headset reports. The accepted installation was not changed.

The user approved keeping the headset-accepted depth path and replacing the dedicated attachment requirement with per-eye composition behavior. Terrain occlusion and dialog priority requirements are unchanged.

Review fixes landed in `f477031` on `hotbar-vr`. The full Windows package and all four simulated OpenXR routes passed, including the actual unset 30 cm default in both eyes and headset-direction fallback. The guarded desktop run with OpenXR off confirmed that mouse-wheel input selected slot 1 from slot 2; visual inspection of the before/after captures confirmed one bottom-aligned stock hotbar, visible meters, and the matching highlight change. Package, captures and receipts: `artifacts/ticket05-review-01` in the ticket 04 checkout. The final package was not installed; real eye tracking with foveation off remains unverified on hardware.

All four temporary ticket worktree tips are integrated. Ordinary `git worktree remove` refused each checkout because it contains SDK submodules. No removals were forced; the worktree entries and validation artifacts remain.
