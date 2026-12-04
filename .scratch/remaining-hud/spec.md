# Complete the VR Gameplay HUD

**Status:** ready-for-agent

## Problem Statement

In the headset I can check my hotbar and survival meters, but I also need to know what I am aiming at, read chat while playing, and glance at the minimap without opening the full map or looking at the desktop.

## Solution

Show the stock crosshair and Aim Prompts at the gameplay aim point. Put passive chat to the left and a gaze-revealed minimap with stereo terrain relief to the right. Reuse the existing VR panel depth settings and keep chat composition and the full map in the Dialog Workspace.

## User Stories

1. As a VR player, I want the crosshair to follow actual gameplay aim, so that it shows what my actions will target even when I look aside.
2. As a VR player, I want the crosshair at the actual block or entity hit in stereo, so that its depth matches the target.
3. As a VR player, I want to see a crosshair when aiming at empty space, so that I can tell where I am aiming without mistaking empty space for a target.
4. As a VR player, I want near and off-screen targets to clip naturally, so that the reticle never shifts to suggest a false target.
5. As a VR player, I want stock action hints alongside the crosshair, so that I can tell what I can do with the target.
6. As a VR player, I want the stock block or entity name and information at the same stereo depth, so that I can identify the target without refocusing.
7. As a VR player, I want Aim Prompts to follow stock visibility and disappear when there is no target, so that stale or disabled hints do not distract me.
8. As a VR player, I want the crosshair and Aim Prompts to disappear when a dialog takes over aiming, so that I see the Menu Pointer instead of a competing gameplay cue.
9. As a VR player, I want passive chat to show stock messages off to the left without a gaze gesture, so that I can notice new messages while playing.
10. As a VR player, I want passive chat to reflect stock channels, message history, and visibility, so that it agrees with interactive chat.
11. As a VR player, I want interactive chat to replace passive chat while I type, so that I see only one chat view.
12. As a VR player, I want the stock minimap off to the right with its normal content and orientation, so that I can navigate without opening the full map.
13. As a VR player, I want the minimap to reveal when I look at it and stay briefly when I look away, so that a quick glance does not make it flicker.
14. As a VR player, I want headset-direction fallback when eye gaze is unavailable, so that I can still reveal the minimap.
15. As a VR player, I want the minimap and hotbar to respond to their own gaze areas, so that glancing at one does not reveal the other.
16. As a VR player, I want the stock minimap setting to take precedence over gaze, so that I can keep the minimap hidden.
17. As a VR player, I want the full map to replace the minimap and leave it eligible again only when stock rules allow, so that I never see duplicate maps.
18. As a VR player, I want to see terrain relief in the minimap with the same Map Height setting as the full map, so that both views represent elevation consistently.
19. As a VR player, I want tiles with no elevation data to remain visible and flat, so that I can still use previously explored map areas.
20. As a VR player, I want the side panels to follow character facing rather than headset turns, so that I can glance at them without dragging them through my view.
21. As a VR player, I want the side panels readable and clear of my central aim area, so that checking them does not obstruct play.
22. As a VR player, I want panel thickness, protrusion, and recession to follow my existing VR settings, so that the new surfaces match the rest of the interface.
23. As a VR player, I want passive chat and minimap behind unrelated dialogs when stock rules allow, so that they do not obscure or intercept Menu Pointer interactions.
24. As a VR player, I want the four new additions hidden during Pause, nested settings, loading, and the front end, so that stale world information does not appear there.
25. As a VR player, I want the existing hotbar, survival meters, and gameplay bindings unchanged, so that the new displays do not change how I play.
26. As a desktop player, I want HUD layout, visibility, and input to behave as before, so that the VR feature has no effect on desktop play.

## Implementation Decisions

- Keep stock gameplay aim, target selection, crosshair visibility, Aim Prompt content and visibility, chat state, and minimap state authoritative. Keep game-specific routing in the game adapter and reuse the existing VR composition paths. The change is presentation-only.
- Place the crosshair at the actual stock hit point and project it for both eyes. Neither headset center nor the Menu Pointer supplies gameplay aim. For a miss, use a finite far point on the stock aim ray and omit Aim Prompts. Do not recenter or pull near or off-screen hits into view.
- Present stock action hints and block/entity name-and-info beside the crosshair at its stereo depth. Keep each prompt's stock visibility rules. Suppress both reticle and prompts when a dialog takes over aiming, even if mouse capture has not changed.
- Place separate passive surfaces off-left for chat and off-right for the minimap, anchored to character facing rather than live head rotation. Tune fixed dimensions and offsets in the headset for a readable glance and an unobstructed central aim area.
- Do not gaze-gate passive chat. When stock rules allow the minimap, use its own gaze area with valid eye gaze or headset-direction fallback. Enter over 100 ms and complete the fade during the hold; fade out over 150 ms after two continuous seconds looking away. Keep hotbar and minimap gaze independent.
- Reuse the existing VR panel thickness (extruded backing), protrusion, and recession settings for the new panel-backed HUD surfaces. Do not add a HUD-specific slider, move the reticle and prompts away from the hit depth, or add pointer targets.
- Reuse the full map's world-anchored stereo terrain relief and its Map Height setting for the minimap. Keep stock map content and orientation, and preserve the flat fallback for tiles without elevation data.
- Keep passive chat and the minimap behind unrelated dialogs when stock rules allow. Route focused chat and the full map through the existing Dialog Workspace, with no duplicate passive surface. Closing the full map restores minimap eligibility only if stock rules allow; the minimap is still gaze-gated. Hide all four additions during Pause, nested settings, loading, and the front end.

## Testing Decisions

- Extend the existing normal-client simulated OpenXR Gameplay HUD scenarios at the composed stereo output. Drive stock state and assert final imagery from both eyes and observable behavior, not private calls, draw counts, or intermediate captures. Ensure the stereo checks reject duplicated-eye output.
- Exercise hit depth on blocks and entities, near/far/no-hit cases, natural clipping, and actual aim versus head-only motion. Check that the stock Aim Prompts change with the target and that a dialog taking over aiming hides the reticle and prompts.
- Exercise stock chat updates and focus transitions; stock minimap eligibility, independent gaze and fallback timing; full map replacement and return; and composition behind unrelated dialogs. Verify that overlapping passive panels do not take Menu Pointer input and that Pause, nested settings, loading, and the front end never show the new HUD elements.
- Verify that shared panel depth changes affect the new panels without shifting aim. Verify visible terrain disparity, response to Map Height, and flat rendering without elevation data. Keep desktop HUD, existing VR hotbar and survival behavior, and interactive chat and full map behavior covered by regression checks.
- Use an approved headset run to judge legibility, stereo comfort, and side-panel sizing and placement. Simulation does not establish those. Follow repository rules: normal installation and existing profile only, applicable deployment and game approval, and no save or settings changes without approval.

## Out of Scope

- Arbitrary mod overlays or unrelated stock HUD elements.
- New or changed gameplay bindings, targeting rules, or gameplay input.
- Desktop HUD changes, hotbar or survival meter redesign, interactive chat or full map redesign, and new HUD-specific depth settings.

## Further Notes

This feature takes up four overlays previously excluded from the hotbar and survival HUD work, without changing its behavior. Stock renderer inspection confirmed that the crosshair requires mouse capture, chat changes between passive and focused modes, and the minimap and full map share the stock map dialog. The finite no-hit fallback distance is left to implementation; it must stay on the aim ray and must not imply a hit.
