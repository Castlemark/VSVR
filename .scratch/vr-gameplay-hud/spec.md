# Add a stereo Gameplay HUD

**Status:** ready-for-agent

## Problem Statement

I can use the 3D menus and dialogs in the headset, but during play I don't have an in-headset equivalent of the stock hotbar and survival meters. I need to see what I'm holding and how my character is doing without opening a dialog or looking at the desktop.

## Solution

Add a display-only **Gameplay HUD** below the character's forward direction. It follows character turns, not headset rotation, so I can glance down to check it and look away without dragging it across my view. It shows stock hotbar icons and survival meters on a shared curved surface. It sits above the world but behind the Dialog Workspace.

## User Stories

1. As a VR player, I want to see my hotbar during gameplay, so that I can check my items without opening Inventory.
2. As a VR player, I want to see which slot is active, so that I know what I'm about to use.
3. As a VR player, I want the highlight to follow selection changes from my existing controls, so that the HUD agrees with the game.
4. As a VR player, I want readable stack counts, so that I know how many items I have left.
5. As a VR player, I want health, satiety, and other meters attached to the stock hotbar, so that I can make the same survival decisions as on desktop.
6. As a VR player, I want those meters to reflect stock values and visibility, so that they don't give me misleading information.
7. As a VR player, I want a compact HUD below forward that faces me when I look down without following my head.
8. As a VR player, I want to glance down without moving the HUD with my head, so that I can look directly at it.
9. As a VR player, I want to look to the side without dragging the HUD with me, so that it can naturally leave my view.
10. As a VR player, I want the HUD to follow a character turn without torso animation sway, so that it stays predictable while I move.
11. As a VR player, I want occupied slots to show stationary stock icons at the row's depth, so that I can read them without separately focusing on the items.
12. As a VR player, I want Inventory item lift to leave the hotbar icons unchanged.
13. As a VR player, I want the meters to sit at the same depth as the hotbar, so that neither appears to float over the other.
14. As a VR player, I want to read the HUD close to a wall, so that terrain cannot take away important information.
15. As a VR player opening Inventory or a chest, I want one hotbar to remain visible when stock rules allow it, so that I can still see my active slots.
16. As a VR player aiming at a dialog, I want overlapping dialog content to appear above the HUD, so that I can see what I'm interacting with.
17. As a VR player using the Menu Pointer, I want the HUD never to catch the ray, so that my presses reach the intended dialog.
18. As a VR player pausing the game, I want the HUD hidden, so that it doesn't compete with Pause or its nested settings.
19. As a VR player loading or leaving a world, I want no Gameplay HUD on loading or front-end screens, so that stale in-world information doesn't leak through.
20. As a VR player returning to gameplay, I want the HUD's visibility to follow the current stock state, so that it returns only when appropriate.
21. As a desktop player, I want the existing HUD layout and interactions to stay unchanged, so that the VR feature doesn't alter normal play.

## Implementation Decisions

- Keep the stock game as the source of truth for hotbar slots, selection, counts, meter values, and stock visibility rules. Reuse stock artwork where practical; the VR layout can differ.
- Use a single curved layout centered on character facing, independent of headset rotation and animated torso sway. The HUD distance slider moves the center 10–80 cm forward (default 30 cm) while preserving the 90 cm width, roughly 65 cm vertical drop, and 48.75 cm curve radius. At each distance, pitch the face toward the neutral eye midpoint, not the live head pose. Share the VR panels' thickness and recession settings.
- Render the Gameplay HUD for each eye. Compose world, then HUD, then dialogs. World depth never occludes the HUD; the Dialog Workspace wins where it overlaps. Overlap does not reposition the HUD. A dedicated HUD depth attachment is not required.
- Use stock icons and place the survival meters on the same curved surface as the row. Keep counts and selected-slot markers legible. Inventory-only item lift, item rotation, hover effects, and press animation do not apply to the HUD.
- Give only the hotbar backing thickness. Keep the stability gear and survival meter artwork face-only, and do not use transparent artwork edges to mask the backing walls.
- Show at most one Gameplay HUD. Keep it visible beside Inventory and chests when stock rules allow. Hide it in Pause and nested settings, the front end, and loading. On return to gameplay, use current stock visibility rather than restoring a stale snapshot.
- When stock rules allow the HUD, looking at the row or attached meters starts a 100 ms fade-in. Finish that fade during the hold even if gaze briefly leaves. After two continuous seconds looking away, fade it out over 150 ms. Use tracked eye gaze when valid, otherwise headset direction. Gaze does not move the HUD or interact with it.
- Do not add a HUD interaction target. The Menu Pointer cannot hit HUD slots, including while Inventory or a chest is open. Existing selection and desktop input behavior remain unchanged.
- Keep game-specific HUD routing in the game adapter and leave the established Menu Panel and Dialog Workspace behavior intact.

## Testing Decisions

- Extend the existing simulated OpenXR Dialog Workspace harness as the primary automated seam. Exercise real stock HUD state and inspect the final composed images from both eyes. Assert observable state and pixels, not private calls, internal draw counts, or intermediate captures as substitutes for final output.
- Test occupied slots in both eyes at different Inventory item lift settings, verify shared meter depth, and ensure the checks distinguish correct per-eye output from duplicated-eye output. Verify that counts and selection indicators remain visible.
- Compare head-only turns with character turns, verifying the HUD's position relative to character facing. Check overlay composition with nearby terrain and with overlapping dialogs; confirm the pointer still targets the dialog, not the HUD.
- Drive stock slot selection, stack and survival status updates, stock HUD visibility, Inventory and chest transitions, Pause and nested settings, and re-entry to gameplay. Check that the HUD does not carry over to loading or the front end, and that desktop presentation and interaction remain unchanged.
- Use the normal Vintage Story installation and existing profile. Follow existing approval and save constraints. The simulated harness cannot establish headset comfort or physical legibility; verify those in an approved headset run, including a downward glance and a head-only turn.

## Out of Scope

- Crosshair, aim prompts, chat, minimap, and arbitrary modded overlays.
- VR-pointer hotbar transfers, new hotbar bindings, or other new gameplay controls.
- Other layout settings, wrist attachment, item rotation, and hover animation.
- General desktop HUD optimizations or changes to desktop layout and behavior.

## Further Notes

The stock desktop hotbar stays visible and interactive when Inventory is open. This pass intentionally preserves its visibility beside item dialogs without adding VR hotbar interaction. "Above the world" is a compositing rule, not a head-locked placement rule.
