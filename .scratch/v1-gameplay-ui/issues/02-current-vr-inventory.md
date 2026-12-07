# Current VR gameplay and UI inventory

Type: task
Status: resolved
Blocked by: None

## Question

What gameplay, input, tracking, UI and HUD capabilities exist in the current code, what is partial or missing, and which documented defects affect them? Record concise evidence with source and roadmap links, separate confirmed implementation from unknown behavior, and avoid treating unrelated work-item decisions as agreements for this map. Do not run the game or implement fixes.

## Answer
Completed a read-only inventory against checked-in source and docs/ROADMAP.md; evidence and paths are in `artifacts/research/v1-current-gameplay-ui-inventory.md`.

Summary: OpenXR stereo rendering and substantial VR menu/dialog/HUD presentation already exist. Current OpenXR controller input is limited to the left-hand GUI pointer (with limited dialog actions) and controller visuals; gameplay movement, look, aiming, hotbar, inventory and world interaction are not mapped to OpenXR actions. Head rotation drives the view, while head translation is not applied as room-scale locomotion and controller poses do not drive a player avatar. The SDL gamepad provides a remappable but partial stock-action set through the desktop input path; it is not OpenXR-controller gameplay support. These observations are consistent with roadmap VR-01's planned gameplay actions and pose/IK work, but the roadmap also labels some GUI coverage planned even though substantial panels and HUD code exists. The inventory lists specific boundaries, source evidence, relevant roadmap defects, and runtime behaviors left unknown.

The roadmap reports VR map-relief wobble, minimap blank patch and relief ripple, focus-loss block selection, and character-equipment relief/placement defects. These were not reproduced; this task did not run the game, tests, or builds. No fixes are proposed here.

This completes the current-code baseline. Remaining V1 requirements, interaction behavior and ordering are already represented by the open map questions, including the dependent mod-added-action-scope ticket. No new questions or invalidations are proposed.
