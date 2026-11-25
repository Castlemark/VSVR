# VulkanStory VR

This context covers rendering Vintage Story in a headset and judging whether the experience meets the V1 target.

## Language

**Native Cadence**:
The rate at which fresh stereo game frames are presented to the headset, excluding repeated, reprojected, or generated frames used in place of a fresh frame.
_Avoid_: Headset FPS, submission rate

**Recommended Eye Size**:
The render dimensions recommended by the active XR runtime for an individual eye, as distinct from physical panel size or streamed video size.
_Avoid_: Advertised resolution, headset resolution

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

### VR front end

**Menu Panel**:
The fixed, curved surface displaying the stock front-end screens in VR.
_Avoid_: Main screen (when referring to the surface)

**Pause Panel**:
The surface displaying the stock Pause dialog over the stereo world. It appears in front of the player each time Pause opens and stays fixed as they look around.

**Menu Pointer**:
The visible ray aimed by the left controller, with a marker where it meets the active panel. Aiming at a control hovers it; the left trigger activates the stock primary-button behavior.
