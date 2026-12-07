# V1 implementation sequence

Type: grilling
Status: resolved
Blocked by: [V1 gameplay and UI gap scope](07-v1-gap-scope.md)

## Question

In what dependency order should the required V1 feature and defect groups be implemented, including only renderer or tracking prerequisites necessary to deliver them? Identify parallelizable groups and the rationale for ordering, without producing detailed implementation tickets or performing the work.

## Answer
## Decision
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
