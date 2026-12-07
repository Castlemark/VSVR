# V1 menus and dialogs

Type: grilling
Status: resolved
Blocked by: [V1 single-player gameplay scenarios](01-v1-gameplay-scenarios.md), [Current VR gameplay and UI inventory](02-current-vr-inventory.md)

## Question

Which front-end screens, in-game dialogs, inventory interactions and mod-provided UI must be usable in V1, and what input and interaction behaviors are required? Distinguish required compatibility from optional or unsupported UI.

## Answer
## Decision
Treat the existing VR panel rendering and layout as the baseline; this decision is about end-to-end interaction, not redesigning the panels. All stock front-end screens and interactive stock dialogs should be usable through their workflows. Use a ray pointer on the configurable primary hand, keep its ray/marker for active-world panels, and retain button-based UI navigation. Support stock activation and secondary action, drag/release, scrolling, dropdowns, inventory interactions and full text editing. Require an in-game VR keyboard independent of SteamVR/OpenXR runtime-specific keyboard facilities for focused stock text fields, preserving ordinary stock edit, submit and cancel behavior; physical keyboard input remains available.

Support standard game and mod dialogs/widgets, including dialogs that capture all inputs, preserving stock modal, focus and input-isolation behavior. No general V1 compatibility guarantee is made for custom-rendered UI that bypasses the normal dialog/widget APIs.

Show the inferred local avatar instead of controller models for in-world panels while the world remains active; keep the pointer ray/marker available. When a panel pauses the world (such as Pause/settings) or there is no world (front-end menu), show tracked controllers and the pointer. The separate `V1 local avatar pose from headset and controllers` decision determines the avatar's detailed pose and movement.

SteamVR has a system virtual keyboard through its OpenVR overlay API, but the app must explicitly call and handle it; no standard OpenXR keyboard call or automatic OpenXR text-field integration was found, and Steam Frame streaming behavior was not verified. See `artifacts/research/steamvr-vr-text-entry.md`. Existing panels/dialog interaction inventory is in `artifacts/research/v1-current-gameplay-ui-inventory.md`. The glossary's `Menu Pointer` definition was updated to reflect the agreed configurable primary controller.

No new tickets, dependencies, fog graduations, invalidations, or existing-ticket out-of-scope changes are proposed. No game, build or tests were run.

User input: Menus and dialogs are already implemented, what remains to be seen is interaction on/within these menus and dialogs
