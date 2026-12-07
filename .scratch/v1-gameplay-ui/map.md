# V1 VR gameplay and UI

Workflow: wayfinder
Status: in progress

## Destination

Agree the V1 scope for single-player VR gameplay and UI, identify missing capabilities and relevant reported defects, and produce a dependency-ordered sequence of feature and defect groups.

## Notes

- This is planning, not implementation or a detailed technical design or implementation-ticket backlog.
- Use the repository glossary and the grilling and domain-modeling skills for human decisions. Treat existing roadmap items and source code as evidence, not automatically approved V1 requirements. Do not import decisions from unrelated work items.
- Include renderer or tracking work only when needed by selected gameplay and UI capabilities. Evaluate reported defects that affect those capabilities.
- Inventory existing behavior from source and documented defects, distinguishing confirmed behavior, gaps and unknowns. Do not run or deploy the game during charting.
- Subsequent work must respect repository guidance for game access, saves and settings, builds, and deferred tests.

## Decisions so far
- [01: V1 single-player gameplay scenarios](issues/01-v1-gameplay-scenarios.md) — Agreed V1 scenario: all stock single-player actions, including stock menus and dialogs, must be available through both (1) native tracked OpenXR-controller interaction and (2) remappable controller-button bindings. Players can choose/mix methods per action; bindings must cover every stock action, not only today's SDL gamepad subset. Native interaction can use spatial/gesture input where appropriate (e.g. swing to mine or slash to attack); bare-hand tracking is not required. Room-scale movement moves the player in-world. The local avatar should infer plausible movement and pose from headset and two controller poses (e.g. raised controller raises its arm, room-scale travel drives walking, facing is inferred); separate body/leg trackers are not required. Detailed locomotion, per-action gestures and UI behavior remain for the dependent decisions.

Steam Frame support means playing on the Windows PC streamed to Steam Frame through SteamVR/OpenXR, not native execution on the headset. V1 should bind the Steam Frame's native OpenXR controller profile and retain generic OpenXR bindings as fallback.

Research found no single open-source library that supplies the full action mapping, remapping, locomotion and avatar solution. The project already uses Silk.NET.OpenXR and has Steam Frame profile support for the menu pointer; the missing work is game-specific gameplay mapping and avatar behavior, not all OpenXR plumbing. The local research artifact `artifacts/research/vr-controls-library-survey.md` compares source-backed references and algorithms: analytic two-bone IK for arms, heuristic/stabilized body yaw, procedural walking from movement, and velocity/collision-gated swing recognition. Vivecraft, Godot XR Tools and VRExpansionPlugin are references rather than drop-in dependencies for this C# mod. No implementation approach or thresholds are locked by this decision.

Mod-added gameplay actions do not inherit the vanilla-action guarantee; decide their V1 scope separately. This does not exclude stock UI or settle support for mod-provided UI, which remains under `V1 menus and dialogs`. No game/build/tests were run, and no implementation changes were made.
- [02: Current VR gameplay and UI inventory](issues/02-current-vr-inventory.md) — Completed a read-only inventory against checked-in source and docs/ROADMAP.md; evidence and paths are in `artifacts/research/v1-current-gameplay-ui-inventory.md`.

Summary: OpenXR stereo rendering and substantial VR menu/dialog/HUD presentation already exist. Current OpenXR controller input is limited to the left-hand GUI pointer (with limited dialog actions) and controller visuals; gameplay movement, look, aiming, hotbar, inventory and world interaction are not mapped to OpenXR actions. Head rotation drives the view, while head translation is not applied as room-scale locomotion and controller poses do not drive a player avatar. The SDL gamepad provides a remappable but partial stock-action set through the desktop input path; it is not OpenXR-controller gameplay support. These observations are consistent with roadmap VR-01's planned gameplay actions and pose/IK work, but the roadmap also labels some GUI coverage planned even though substantial panels and HUD code exists. The inventory lists specific boundaries, source evidence, relevant roadmap defects, and runtime behaviors left unknown.

The roadmap reports VR map-relief wobble, minimap blank patch and relief ripple, focus-loss block selection, and character-equipment relief/placement defects. These were not reproduced; this task did not run the game, tests, or builds. No fixes are proposed here.

This completes the current-code baseline. Remaining V1 requirements, interaction behavior and ordering are already represented by the open map questions, including the dependent mod-added-action-scope ticket. No new questions or invalidations are proposed.
- [09: V1 mod-added gameplay action scope](issues/09-v1-mod-added-gameplay-action-scope.md) — ## Decision
Mod-added gameplay actions are out of scope for V1. V1 does not guarantee VR support for arbitrary actions added by mods, and this decision does not require a general VR action API for third-party mods.

Examples discussed to make the boundary concrete: XSkills registers an extra `R` hotkey to switch to its skill hotbar (`https://github.com/Xandu93/VSMods`, `mods/xskills/src/XSkills.cs`); CarryCapacity adds a context-dependent carry action requiring sneak + held right-click with empty hands (`https://github.com/copygirl/CarryCapacity`). Neither custom behavior is required to have VR controls in V1. Current repository inspection also found no general bridge from arbitrary registered mod hotkeys to OpenXR bindings or gesture mappings (`src/VulkanStory.Game/HotkeyRegistrationConsumerPatches.cs`, `src/VulkanStory.Game/Input/SdlGamepadInput.cs`, `src/VulkanStory.Game/Input/ControllerSettingsDialog.cs`). These examples illustrate action shapes, not promises about mod version compatibility or popularity.

Preserve supported VR input through the vanilla action path when a mod changes the effect of a vanilla action; V1 does not guarantee that the mod's custom behavior will be represented correctly. Mod-provided UI is not excluded by this decision and remains for `V1 menus and dialogs`.

No new tickets, dependencies, fog graduations, or invalidations are proposed. This decision classifies mod-added gameplay actions as out of scope; the ticket itself resolves the scope question and remains on the route. No code, game, build, or tests were run.
- [03: V1 locomotion and tracking](issues/03-locomotion-and-tracking.md) — ## Decision
V1 locomotion is standing-only and supports room-scale walking and joystick locomotion concurrently. No teleport locomotion is required. Keep remappable controller-button/joystick controls for jump, sprint and sneak; they remain usable at the same time as physical movement. Physical crouching also activates sneak. Sneak stays active while either the player remains physically crouched or the sneak button remains held, and ends only when both conditions are released. Physical body/head orientation determines facing, with remappable snap turning or smooth joystick turning also available.

This selects translational room-scale head movement rather than the glossary's Rotation-only Head Tracking behavior. It makes no claim to support seated play. It does not choose implementation details such as tracking-origin calibration or collision handling.

This behavior refines the earlier V1 scenario decision: room-scale movement is combined with, not substituted for, joystick/button locomotion. Jump and sprint remain button actions; teleport and seated mode are not V1 requirements. Existing research on pose/locomotion approaches is at `artifacts/research/vr-controls-library-survey.md`; no algorithm, threshold, or implementation is selected here. The next relevant decision is `V1 gameplay input and interaction` for remaining gameplay controls/aiming/selection; menu/dialog and HUD decisions remain separate.

No new tickets, dependencies, fog graduations, invalidations, or existing-ticket out-of-scope changes are proposed. No code, game, build, or tests were run.
- [04: V1 gameplay input and interaction](issues/04-gameplay-input-and-interaction.md) — ## Decision
For native VR gameplay interaction, the player can configure left- or right-hand primary-controller dominance. Target selection follows a controller-aligned reticle, independently of head gaze. A mining or attack swing and its remappable button alternative invoke the same stock primary action for the currently selected item. The target is captured when the swing begins; normal game target, reach, item-validity, mining-progress, cooldown, and combat rules remain authoritative. Do not require the rendered tool to physically collide with the target or introduce a separate VR-only action/damage system. For non-swing actions such as place/use/interact and secondary actions, point with the primary controller and use its trigger or the second trigger as applicable; physical contact/grabbing is not required. Gesture and button methods work concurrently, without a global mode switch. Keyboard/mouse and SDL gamepads remain optional input alternatives while OpenXR is active.

This applies the agreed stock-action scope from `V1 single-player gameplay scenarios`. Mod-added gameplay actions remain out of scope per `V1 mod-added gameplay action scope`; mod-provided UI remains for its separate decision. Detailed avatar-pose mapping is not part of this input decision and will be asked separately.
- [05: V1 menus and dialogs](issues/05-menus-and-dialogs.md) — ## Decision
Treat the existing VR panel rendering and layout as the baseline; this decision is about end-to-end interaction, not redesigning the panels. All stock front-end screens and interactive stock dialogs should be usable through their workflows. Use a ray pointer on the configurable primary hand, keep its ray/marker for active-world panels, and retain button-based UI navigation. Support stock activation and secondary action, drag/release, scrolling, dropdowns, inventory interactions and full text editing. Require an in-game VR keyboard independent of SteamVR/OpenXR runtime-specific keyboard facilities for focused stock text fields, preserving ordinary stock edit, submit and cancel behavior; physical keyboard input remains available.

Support standard game and mod dialogs/widgets, including dialogs that capture all inputs, preserving stock modal, focus and input-isolation behavior. No general V1 compatibility guarantee is made for custom-rendered UI that bypasses the normal dialog/widget APIs.

Show the inferred local avatar instead of controller models for in-world panels while the world remains active; keep the pointer ray/marker available. When a panel pauses the world (such as Pause/settings) or there is no world (front-end menu), show tracked controllers and the pointer. The separate `V1 local avatar pose from headset and controllers` decision determines the avatar's detailed pose and movement.

SteamVR has a system virtual keyboard through its OpenVR overlay API, but the app must explicitly call and handle it; no standard OpenXR keyboard call or automatic OpenXR text-field integration was found, and Steam Frame streaming behavior was not verified. See `artifacts/research/steamvr-vr-text-entry.md`. Existing panels/dialog interaction inventory is in `artifacts/research/v1-current-gameplay-ui-inventory.md`. The glossary's `Menu Pointer` definition was updated to reflect the agreed configurable primary controller.

No new tickets, dependencies, fog graduations, invalidations, or existing-ticket out-of-scope changes are proposed. No game, build or tests were run.
- [06: V1 gameplay HUD](issues/06-gameplay-hud.md) — ## Decision
Keep the current Gameplay HUD rendering and visibility behavior as the baseline; this decision specifies interactions, not a visual redesign. During ordinary gameplay, the controller ray can select a hotbar slot by clicking it; retain remappable controller actions for slot selection and previous/next navigation as well. If the ray is hovering a hotbar slot, its click takes priority over the world action so one press cannot both select a slot and mine/attack; outside a hotbar slot, the click continues through the normal world-action path.

When the inventory GUI is open, hotbar and inventory slots use the stock desktop click-and-drag behavior for picking up, placing and transferring items. In that GUI context, stock inventory input takes precedence over gameplay world actions.

The minimap, status meters, aim prompts, crosshair and passive chat messages remain informational/display-only; do not add click targets or novel interactions to them. Use the stock map and chat actions to open their separate interactive dialogs, which are covered by `V1 menus and dialogs`. World aiming and target selection remain as decided in `V1 gameplay input and interaction`.

No new tickets, dependencies, fog graduations, invalidations, or existing-ticket out-of-scope changes are proposed. This resolves the apparent conflict between mirroring desktop HUD behavior and the explicit VR hotbar-click enhancement: ordinary HUD hotbar click-to-select is a VR enhancement; inventory-open click-and-drag retains stock behavior. No code, game, build, or tests were run.
- [07: V1 gameplay and UI gap scope](issues/07-v1-gap-scope.md) — ## Decision
The V1 gap is primarily missing gameplay input/tracking and incomplete interaction—not the existence of stereo rendering or VR panels. The checked-in inventory is in `artifacts/research/v1-current-gameplay-ui-inventory.md`; it confirms stereo rendering and substantial menu/dialog/HUD presentation, but the current OpenXR gameplay action path, room-scale mapping, local avatar mapping, full stock UI input and agreed HUD interaction are absent or incomplete.

Required V1 capability groups and their user-agreed observable outcomes are captured in the linked decisions:
- **Tracked gameplay input and targeting** (`V1 single-player gameplay scenarios`, `V1 gameplay input and interaction`): stock single-player actions available through native tracked-controller interaction and remappable controller bindings, with configurable primary hand, controller-directed target selection, stock action rules, and Steam Frame plus generic OpenXR profile support.
- **Locomotion/tracking** (`V1 locomotion and tracking`): standing room-scale and joystick locomotion concurrently; physical crouch and button sneak; physical facing and remappable snap/smooth turning; no teleport or seated-mode requirement.
- **Local avatar pose**: plausible local pose from headset/controller tracking is in scope, but detailed visible behavior is not yet decided. That remaining decision is tracked in `V1 local avatar pose from headset and controllers`.
- **Stock UI interaction** (`V1 menus and dialogs`): complete stock menu/dialog workflows, controller pointer and button navigation, text entry with an in-game VR keyboard, and standard game/mod widgets including input-capturing dialogs; no general guarantee for custom-rendered UI that bypasses those APIs.
- **HUD interaction** (`V1 gameplay HUD`): controller-ray hotbar selection in ordinary play without also triggering a world action; stock click-and-drag slot behavior when inventory is open. Other listed HUD information remains display-only.

**Known-issue disposition:** the user reports the minimap blank patch, minimap relief ripple, and character-equipment appearance/slide issues are fixed. These reports are not independently verified, and `docs/ROADMAP.md` still lists them. The old viewport-aligned full-map wobble is not applicable to the current world-anchored build. The focus-loss block-selection problem is covered by the agreed controller-directed aiming path rather than a separate V1 fix. No other current V1-specific reported defect was identified in this decision; unrelated renderer/performance/reliability defects remain outside the destination unless they prevent a required capability.

**Out of scope:** mod-added gameplay actions and a general third-party VR action API; seated mode; teleport locomotion; compatibility guarantees for custom-rendered mod UI; multiplayer; standalone release-readiness/performance/stability; ray tracing, shader packs and unrelated desktop features.

The remaining map work is now sharp: finish the local avatar pose decision in `V1 local avatar pose from headset and controllers`, then decide the dependency-ordered feature/defect groups in `V1 implementation sequence`. No implementation plan details or algorithms are selected here. No code, game, build or tests were run.
- [10: V1 local avatar pose from headset and controllers](issues/10-v1-local-avatar-pose-from-headset-and-controllers.md) — ## Decision
The local player avatar in V1 follows the headset and tracked controller poses: show a head following HMD pose and both arms/hands following their corresponding controllers with plausible shoulder/elbow articulation and bounded reach. Mirror tracked-controller gestures such as mining/attack swings. Keep the torso/root grounded to the game character and orient body yaw to the agreed player-facing direction, not every small head glance. Combined room-scale and joystick locomotion move the avatar root; walking animation reflects actual travel, not controller swinging alone. Physical crouching lowers the avatar's head/torso and uses a crouched/low posture alongside the agreed sneak activation.

When controller tracking is partially or fully lost, retain valid tracked parts; do not apply invalid poses or freeze/hide the whole avatar. Return the affected arm smoothly to a neutral/stock-animation fallback and resume tracking without snapping the full avatar. Show the avatar in active-world gameplay and in-world dialogs while the world remains active; for paused panels and no-world front-end menus, show the tracked controller models and pointer as decided in `V1 menus and dialogs`. This requirement is for the local player only; multiplayer pose streaming remains out of scope.

This specifies observable behavior, not an IK, filtering, calibration, or animation algorithm. The source-backed algorithm survey remains at `artifacts/research/vr-controls-library-survey.md`; no algorithm was selected by this ticket. No new tickets, dependencies, fog graduations, invalidations, or existing-ticket out-of-scope changes are proposed. No code, game, build, or tests were run.
- [08: V1 implementation sequence](issues/08-implementation-sequence.md) — ## Decision
Implement the V1 groups in this dependency order:

1. **Shared OpenXR input and tracking prerequisites:** complete only the action/profile/pose plumbing required by the agreed V1 behaviors, including configurable primary hand, remappable stock-action bindings, Steam Frame's native controller profile, and generic OpenXR fallback. Reuse existing OpenXR, controller-pose, and UI-pointer infrastructure where it already works; this is not a renderer rewrite.
2. **Locomotion and tracking behavior:** add standing room-scale movement alongside joystick movement, physical crouch/button sneak, physical facing, and remappable snap or smooth turning. This builds on the shared tracking and input foundation.
3. **Controller-aimed vanilla world actions:** implement target selection, swing/button equivalence, point-and-trigger actions, and stock action-rule preservation on the shared input foundation.
4. **Local avatar pose:** implement the agreed head/arm/root/facing/crouch behavior after tracking and locomotion are available, including graceful partial tracking loss.
5. **Stock menu/dialog interaction:** complete controller-pointer and button workflows, text editing with an in-game VR keyboard, and standard widget/modal behavior, using the existing panel rendering/layout as baseline.
6. **Gameplay HUD interaction:** add ordinary-gameplay hotbar ray-click selection and inventory-context drag/drop, after world actions and dialog/UI input are integrated so click priority is unambiguous.

Keep these groups sequential in the order above; no parallel workstreams are selected. This follows the user's preference to sequence world aiming/actions before avatar pose, then menus/dialogs. The HUD interaction follows those groups because its click arbitration must not also trigger a world action and must yield to stock inventory interaction.

The reported minimap and character-equipment visual issues are user-reported fixed, not independently verified; do not schedule separate defect-fix phases for them. The old viewport-aligned map wobble is not applicable, and focus-loss block selection is covered by controller-directed aiming. Do not add a renderer-wide prerequisite or unrelated defect work unless a required V1 behavior proves blocked. No implementation tickets or algorithm choices are created here.

No game, build, or tests were run; this is a planning decision. Verification belongs with implementation and must respect the repository's normal-install/profile constraints and deferred-test guidance.

## Follow-up
Add the decision ticket `V1 local avatar pose from headset and controllers`, blocked by `V1 locomotion and tracking` and this ticket. It will decide how headset and controller poses drive the local avatar's arms, torso, facing, root/position and lower-body animation, given the standing room-scale plus joystick locomotion decision and no separate body/leg trackers. The earlier scenario settled only the high-level goal of inferring a plausible local pose; it did not settle the detailed mapping.

No existing tickets are invalidated or ruled out of scope by this answer. No game, build, or tests were run.

## Fog


## Out of scope

- Multiplayer, including networked VR pose visibility.
- Standalone release readiness, including hardware support, performance, stability and installation as independent goals.
- Desktop ray tracing, VR ray tracing, shader packs, and unrelated desktop features.
