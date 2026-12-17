# VulkanStory VR

This context covers rendering Vintage Story in a headset and judging whether the experience meets the V1 target.

## Language

**Native Cadence**:
The rate at which fresh stereo game frames are presented to the headset, excluding repeated, reprojected, or generated frames used in place of a fresh frame.
_Avoid_: Headset FPS, submission rate

**Reprojection Data**:
Scene depth, player movement and motion vectors supplied to help the headset runtime reconstruct views between fresh stereo frames. Supplying these inputs neither sets a frame rate nor implies that Motion Smoothing is active.

**Motion Smoothing**:
The headset runtime's synthesis of intermediate frames to represent motion between fresh stereo game frames. Correcting the view for a newer head pose alone is not Motion Smoothing.

**Recommended Eye Size**:
The render dimensions recommended by the active XR runtime for an individual eye, as distinct from physical panel size or streamed video size.
_Avoid_: Advertised resolution, headset resolution

**Internal Eye Size**:
The dimensions of one eye's world image before reconstruction to that eye's Recommended Eye Size.

**Eye Temporal State**:
An eye's image history, motion vectors relative to its own previous view, and applied jitter. Each eye has its own state even when both eyes use the same jitter phase.

**Multiview**:
A single draw for both eyes, with each eye retaining its own viewpoint, visibility and Eye Temporal State. Replaying the same draw list once per eye is not Multiview.

**Direct Composition**:
The final combination of scene and interface elements in the eye image submitted to the headset, without a separate flip or copy of the finished image.

**Medium Quality Profile**:
The agreed stock world-graphics settings for evaluating V1: Medium where available and enabled for on/off world effects.
_Avoid_: Medium preset

**Rotation-only Head Tracking**:
Head orientation changes the player's view around the in-game camera anchor; physical leaning and stepping do not move the anchor. The two eyes still have distinct viewpoints.
_Avoid_: Full head tracking, 6DoF

**Application-side Foveation**:
An uneven distribution of rendering detail across the eye view that reduces game rendering work before the image is streamed.
_Avoid_: Foveated Streaming

**Foveated Streaming**:
An uneven distribution of streamed video quality across the eye view, distinct from how much work the game does to render it.

### VR locomotion

**Room-scale Movement**:
Physical steps move the player through the game world, even while the joystick is also moving the player.

**Lean Distance**:
The horizontal distance the player can lean from a neutral stance without moving their in-game feet. It does not keep the body behind the head during walking.

**Player Facing**:
The horizontal direction the player's body faces in the game world. A brief glance to one side need not change it.

**Controller Facing**:
The horizontal direction pointed by the controller supplying movement, regardless of which hand is the Primary Hand.

### VR front end

**Menu Panel**:
The fixed, curved surface displaying the stock front-end screens in VR.
_Avoid_: Main screen (when referring to the surface)

### In-game dialogs

**In-game Dialog Panel**:
The surface displaying an interactive stock or modded dialog over the world in VR. It is distinct from the Gameplay HUD and the front-end Menu Panel.

**Dialog Workspace**:
The shared, anchored surface where In-game Dialog Panels appear together at a common distance and scale.

**Dialog Row**:
The horizontal arrangement of In-game Dialog Panels within the Dialog Workspace. Its center is the middle panel's midpoint for an odd number of panels and the midpoint of the middle gap for an even number.

**Pause Panel**:
The surface displaying the stock Pause dialog over the stereo world. It appears in front of the player each time Pause opens and stays fixed as they look around.

### In-game HUD

**Gameplay HUD**:
The in-game display for the hotbar, survival status, crosshair, aim prompts, chat messages, and minimap. It is distinct from the In-game Dialog Panels used to compose chat or view the full map.

**Aim Prompts**:
The stock action hints and block or entity information for the current gameplay target.

### Shared input

**Primary Hand**:
The hand the player chooses for pointing at panels and aiming in the world. Changing it swaps trigger roles, not explicitly left- or right-handed controls.

**Primary Trigger**:
The trigger on the Primary Hand.

**Secondary Trigger**:
The trigger on the hand opposite the Primary Hand.

**Movement Stick Click**:
Pressing down on the joystick assigned to Movement. It follows the movement joystick when the player swaps sticks.

**Turning Stick Click**:
Pressing down on the joystick assigned to Turning. It follows the turning joystick when the player swaps sticks.

**Controller Layout**:
The player's saved assignments of physical controls, trigger and stick-click roles and optional modifier combinations to stock actions for one VR controller type. Each controller type recalls its own layout.

**Menu Pointer**:
The visible ray aimed by the Primary Hand, with a marker where it meets the active panel. Aiming at a control hovers it; the pointing hand's trigger always provides the stock primary click, regardless of custom bindings.

### VR UI depth

**Control Depth**:
The stereo distance of an interactive control relative to its panel or Depth Shelf. Controls lift on hover without changing their hit areas.
_Avoid_: 3D hitbox, 2D scaling

**Activation Motion**:
The control-specific movement that responds to a press, drag, or change of state. A button depresses; a slider tilts in the direction of its drag.

**Depth Shelf**:
A visible group, such as an inventory grid, that sits at a steady stereo depth relative to its panel. Controls in the group have their own Control Depth relative to the shelf.
_Avoid_: Dialog Panel, layout group
