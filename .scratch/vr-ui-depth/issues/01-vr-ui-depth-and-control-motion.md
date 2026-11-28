# VR UI depth and control motion

**Status:** `ready-for-agent`

## Problem Statement

The Menu Panel, Pause Panel, and In-game Dialog Panels already appear in stereo, but the widgets on each panel still look like part of a flat image. Hovering a control does not bring it forward, pressing or dragging it does not feel like moving a physical control, and groups such as the inventory grid do not stand apart from the panel. Players should get this feedback in both stock and mod menus without giving up the input behavior or frame pacing they have today.

## Solution

Add opt-in stereo **Control Depth** to all identifiable, enabled stock controls, including when mods use them. Hover lifts a control as a unit. **Activation Motion** depends on what the control does: buttons depress, sliders tilt with their drag, switches move toward their new state, and dropdowns tilt open with their lists attached. Identifiable visible groups such as inventory grids sit on steady **Depth Shelves**.

Use the same behavior on the front-end Menu Panel, Pause Panel, and interactive panels in the Dialog Workspace. Keep layout, hit areas, the Menu Pointer marker, and stock GUI input unchanged. Custom-drawn controls that cannot be separated safely stay flat and usable. Compare Steam Frame Native Cadence with the feature on and off before considering a default change.

## User Stories

1. As a VR player, I want the control I point at to lift toward me in true stereo, so that I can see what I am targeting.
2. As a VR player, I want the whole control to lift together, so that its label, track, thumb, or face does not look detached.
3. As a VR player, I want only the targeted control to lift, so that nearby controls and the panel stay steady.
4. As a VR player, I want a button to depress when I press it, so that the motion matches what the button does.
5. As a VR player, I want a slider to start level and tilt in the direction I drag, so that I can see the direction of adjustment.
6. As a VR player, I want a slider to reverse its tilt when I reverse direction and ease toward level when I stop moving, so that it reflects motion without ending the drag.
7. As a VR player, I want a held control to stay engaged outside its hit area until stock input releases or cancels it, so that I can finish a drag normally.
8. As a VR player, I want switches to move toward their new state, so that a toggle looks different from a momentary button.
9. As a VR player, I want a dropdown to tilt open with its list attached, so that the choices still look like part of the same control.
10. As a VR player, I want dropdown choices to remain selectable and close as they do now, so that animation never changes what gets selected.
11. As a VR player, I want a scrollbar to respond along its drag axis, so that the motion matches how I scroll.
12. As a VR player, I want disabled controls to stay put, so that depth does not imply they are available.
13. As a VR player, I want the inventory grid to sit at a steady depth, so that I can distinguish it from the main panel without the whole grid moving as I aim across it.
14. As a VR player, I want a control on a Depth Shelf to move relative to that shelf, so that it still feels attached to its group.
15. As a VR player, I want my Menu Pointer marker and hit areas to stay steady, so that I do not have to re-aim after an animation.
16. As a VR player, I want targeting, dragging, and release timing to stay the same, so that I do not get missed clicks, duplicate activations, or unintended drops.
17. As a VR player, I want covered or scrolled-off controls to stay hidden, so that depth does not break modal or viewport boundaries.
18. As a VR player, I want animation to stop when tracking is lost or a dialog disappears, so that stale controls do not linger or activate.
19. As a VR player, I want the front end, Pause, and in-game dialogs to feel consistent, so that I do not need to relearn feedback between screens.
20. As a mod user, I want stock widgets in mod menus to gain the same depth automatically, so that mods do not need separate support.
21. As a mod user, I want custom-drawn controls to stay usable when they cannot gain depth, so that visual enhancements do not break a menu.
22. As a keyboard or mouse user, I want controls to keep their existing behavior without new depth animations from those inputs, so that my usual workflow stays intact.
23. As a VR player, I want the passive HUD and loading screens to look and behave as before, so that the feature affects only interactive menus and dialogs.
24. As a Steam Frame player, I want to opt in and turn the effect off, so that I can choose between the added feedback and the current panel rendering.
25. As a Steam Frame player, I want a matched on/off cadence comparison before the effect becomes a default, so that the default is based on headset performance rather than appearance alone.

## Implementation Decisions

- **Keep one cross-menu path.** The current panel compositor receives a finished GUI image. Associate eligible controls and visible groups with their own visuals before they are flattened, at the stock GUI draw/composition boundary. Feed those visuals into the existing stereo panel composition. Do not infer widget boundaries from pixels or add menu-specific patches.
- **Keep the stock GUI authoritative.** Use real widget identity, draw order, clipping, enabled state, and gesture ownership. Preserve pointer mapping, input dispatch, callbacks, hit areas, and modal order. Depth is presentation only. Sample the interaction state once for the stereo frame so both eyes see the same motion and no input is dispatched again during either eye draw.
- **Separate shared hover from type-specific activation.** All eligible controls lift on Menu Pointer hover. Buttons depress; sliders lift as a track-and-thumb unit, start level on press, tilt with drag direction, reverse with the drag, and ease toward level when stationary; switches move toward their resulting state; dropdowns tilt open with their lists attached; scrollbars follow their drag axis. For other standard controls, choose motion that matches their behavior by control type rather than applying a generic button press. Preserve keyboard and mouse behavior without adding animation triggers for them.
- **Follow stock gesture lifetime.** A held control stays engaged until release or cancellation, even when the pointer leaves its hit area. Afterward, return to hover or idle as appropriate. Do not retain visual state across replacement or closure of the owning control, or invent input events on tracking or focus loss.
- **Keep Depth Shelves steady.** Use a shallow, fixed offset for identifiable visible containers such as the inventory grid. Child controls move relative to that depth. Do not treat every layout group as a visible shelf or animate the entire container on hover.
- **Prefer compatibility over partial separation.** Preserve authored layout, stacking, scissor bounds, visible popup rules, and modal precedence. If separating a control would duplicate its pixels, lose part of its visual, or let it escape those boundaries, leave it in the existing flat capture and preserve stock input. Mods using eligible stock controls need no registration. Custom-drawn controls that cannot be identified and separated reliably stay flat.
- **Start opt-in.** With the feature off, use the existing panel rendering path. Tune depth, tilt, duration, and easing on the headset rather than fixing numeric values in this spec. Measure matched Steam Frame scenes before proposing a default change.

## Testing Decisions

- **Primary seam: the existing simulated stereo GUI scenario.** Drive the Menu Pointer through the same stock GUI dispatch used in play and observe both eye images and the action the game actually performs. Use the existing stereo panel and Dialog Workspace scenarios as prior art for pointer targeting, Map scroll, inventory transfers, and transitions out of Pause. Prefer this seam over widget-hook tests or new test-only dispatch paths.
- Exercise the front-end Menu Panel, Pause Panel, and an In-game Dialog Panel. Cover a button, slider, switch, dropdown and list, scrollbar, inventory Depth Shelf, and a mod dialog using stock widgets. Check stereo separation against the owning surface; a 2D size change alone is not a pass. The representative cases are a test plan, not a limit on eligible control support.
- Check slider direction changes and stationary holds, release outside the control, disabled widgets, clipped or covered controls, and closure or focus loss during a gesture. Verify that the relevant action still happens exactly as before, without a duplicate click, extra drop, or stale visual. Check that a custom-drawn control remains flat and usable.
- **Steam Frame acceptance:** Check that motion reads as subtle physical feedback without displacing the pointer marker. Compare Native Cadence with depth on and off using the same refresh rate, Recommended Eye Size, quality settings, and repeatable interactions, including an in-world Dialog Workspace scene. Record fresh-frame cadence separately from repeated or reprojected frames. If depth compromises cadence, keep it opt-in and use the findings to guide optimization. Synthetic stereo checks cannot substitute for headset comfort or performance checks.

## Out of Scope

- Passive HUD effects, loading-screen animation, non-VR UI changes, and desktop mirror changes.
- Changing panel layout, input semantics, pointer placement, action bindings, or adding physical 3D hitboxes.
- Inferring custom control geometry from pixels, requiring per-menu registration, or shipping a public custom-control opt-in API.
- Fixed motion tuning values, guaranteeing an animation for inseparable artwork, or turning the feature on by default before measured acceptance.

## Further Notes

The first headset check should include a stock menu button, a settings slider, an inventory grid, and a mod dialog using stock controls. It proves the shared approach; it does not defer the agreed support for other eligible standard controls. Headset validation is a separate, authorized run on the normal game installation and profile.
