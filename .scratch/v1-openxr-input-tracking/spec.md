# V1 shared OpenXR input and tracking

Status: ready-for-agent

## Problem Statement

The Menu Pointer is fixed to the left hand. SDL gamepad settings cannot remap OpenXR controllers, and gameplay lacks a shared source of controller actions and tracking. Players cannot choose their pointing hand or keep a familiar layout across controller changes.

## Solution

Let players configure and save OpenXR controls in-game using the Menu Pointer. Recall a Controller Layout for each controller type. Give the existing pointer and future V1 features consistent action and pose data without requiring a switch between physical and button-based play.

## User Stories

1. As a player, I want to open input settings with the Menu Pointer, so that I need no desktop input.
2. As a player, I want to choose either Primary Hand, so that I can point and aim comfortably.
3. As a player, I want buttons and sticks to stay on their physical sides, so that changing hands preserves muscle memory.
4. As a player, I want the pointing trigger always to click, so that remapping cannot lock me out of settings.
5. As a player, I want settings to survive restart, so that I configure them only once.
6. As a Steam Frame player, I want native controller bindings while streaming from Windows, so that I can use my controller's available inputs.
7. As a player on another OpenXR controller, I want compatible fallback controls, so that I can still point and select.
8. As a player, I want separate layouts recalled automatically, so that changing devices does not overwrite my preferences.
9. As a new player, I want common actions preassigned, so that I can start without mapping everything.
10. As a player, I want every stock single-player action listed, including unbound actions, so that I can assign less common controls.
11. As a player, I want modifier combinations, so that a limited set of buttons can cover more actions.
12. As a player, I want conflicts explained before replacement, so that I do not accidentally lose a binding.
13. As a player, I want tracked movement and button input available together, so that I can mix them per action.
14. As a player, I want a drag cancelled if tracking fails, so that recovery cannot cause an unintended click or drop.
15. As a player, I want unaffected tracking and inputs to continue, so that losing one hand does not disable the other.
16. As a player, I want keyboard, mouse and SDL controls to remain available, so that I can use existing alternatives.

## Implementation Decisions

- Extend existing OpenXR sampling, controller poses, settings and Menu Pointer routing. Keep stock action meanings and preferences in the game layer, outside the renderer and providers.
- Supply one coherent sample per frame, independent of pointer visibility. Include time, reference space, headset pose, each physical hand's aim and grip poses, independent validity and tracking flags, active profiles and available controls. Expose analog values and pressed, held, released or cancelled states. Never present stale data as current.
- Use the stock game's single-player controls and hotkeys as the inventory, supplementing them with stock pointer, navigation and continuous actions not listed as hotkeys. Include movement, turning, jump, sprint, sneak, world actions, hotbar, inventory, menus, dialogs and editing commands. Exclude mod-only actions. Bind commands, not individual widgets or typed characters.
- Prefer native Steam Frame; retain Touch and Simple Controller fallback suggestions. Map only supported controls. Use select for primary click where no trigger exists. Show unavailable assignments without deleting them.
- Start with the existing left-hand pointer. Where supported, default left stick to movement, right stick to turning, right/left triggers to primary/secondary world action, and available face buttons to jump, sneak, sprint and inventory in that order. Preserve existing UI click, secondary and scroll behavior. Leave unsupported or less common actions visibly unbound.
- Save Primary Hand independently of per-type layouts. Allow assignment, replacement and clearing. Require confirmation before replacing an identical binding in the same context. A held modifier plus button takes precedence over the plain button; releasing the modifier must not fire the plain action.
- Reserve pointing-hand trigger/select for primary UI click while the pointer owns input. Do not dispatch duplicate clicks. Cancel affected presses on tracking, focus, target ownership, hand or profile loss/change. Require release and a fresh press after recovery; never switch hands automatically.
- Deliver settings and existing pointer behavior end to end. Report gameplay actions without executing later gameplay features. For example, Jump produces an action transition, not player movement.

## Testing Decisions

Use **one primary automated test boundary: the game input bridge**. Follow `InputArbitrationTests`: supply controlled frame sequences and observe action states, tracking validity, delivered UI events and settings after reload. Test outcomes, not internal calls or storage format.

Cover both hands, reserved click, profile changes and restoration, generic fallback, stock-action coverage, modifiers and conflicts, analog and held inputs, partial loss mid-drag, recovery while held, and desktop coexistence. Verify that gameplay samples continue with no panel open.

Defer tests until renderer, SDL and provider integration is complete. Later, the user verifies real Frame and fallback bindings and pointer-only settings access using the normal installation and existing profile. Simulated frames cannot prove runtime binding acceptance.

## Out of Scope

Locomotion execution, swing detection, targeting, avatar animation, expanded dialog workflows, VR keyboard, HUD arbitration, mod-added gameplay actions, third-party action APIs, multiplayer and renderer redesign.

## Further Notes

This is group 1 of the [V1 Wayfinder sequence](../v1-gameplay-ui/issues/08-implementation-sequence.md). The stock action list and per-profile control assignments must be checked against the supported game and runtime during implementation. A generic controller need not supply controls it physically lacks.
