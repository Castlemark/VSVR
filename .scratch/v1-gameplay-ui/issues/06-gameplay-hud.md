# V1 gameplay HUD

Type: grilling
Status: resolved
Blocked by: [V1 single-player gameplay scenarios](01-v1-gameplay-scenarios.md), [Current VR gameplay and UI inventory](02-current-vr-inventory.md)

## Question

Which gameplay HUD information and interactions must V1 provide in the headset, including aiming, status, hotbar, chat and maps where relevant to the agreed scenarios? Decide the required behavior and identify gaps without assuming current presentation is sufficient.

## Answer
## Decision
Keep the current Gameplay HUD rendering and visibility behavior as the baseline; this decision specifies interactions, not a visual redesign. During ordinary gameplay, the controller ray can select a hotbar slot by clicking it; retain remappable controller actions for slot selection and previous/next navigation as well. If the ray is hovering a hotbar slot, its click takes priority over the world action so one press cannot both select a slot and mine/attack; outside a hotbar slot, the click continues through the normal world-action path.

When the inventory GUI is open, hotbar and inventory slots use the stock desktop click-and-drag behavior for picking up, placing and transferring items. In that GUI context, stock inventory input takes precedence over gameplay world actions.

The minimap, status meters, aim prompts, crosshair and passive chat messages remain informational/display-only; do not add click targets or novel interactions to them. Use the stock map and chat actions to open their separate interactive dialogs, which are covered by `V1 menus and dialogs`. World aiming and target selection remain as decided in `V1 gameplay input and interaction`.

No new tickets, dependencies, fog graduations, invalidations, or existing-ticket out-of-scope changes are proposed. This resolves the apparent conflict between mirroring desktop HUD behavior and the explicit VR hotbar-click enhancement: ordinary HUD hotbar click-to-select is a VR enhancement; inventory-open click-and-drag retains stock behavior. No code, game, build, or tests were run.

User input: Gameplay hud rendering and visibility is implemented, where missing interaction
