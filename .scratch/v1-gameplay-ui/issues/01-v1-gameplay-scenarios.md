# V1 single-player gameplay scenarios

Type: grilling
Status: resolved
Blocked by: None

## Question

Which single-player gameplay scenarios must V1 support in VR, and what may remain desktop-only or outside V1? Define the intended play experience and its boundaries without assuming every desktop activity must work in VR.

## Answer
Agreed V1 scenario: all stock single-player actions, including stock menus and dialogs, must be available through both (1) native tracked OpenXR-controller interaction and (2) remappable controller-button bindings. Players can choose/mix methods per action; bindings must cover every stock action, not only today's SDL gamepad subset. Native interaction can use spatial/gesture input where appropriate (e.g. swing to mine or slash to attack); bare-hand tracking is not required. Room-scale movement moves the player in-world. The local avatar should infer plausible movement and pose from headset and two controller poses (e.g. raised controller raises its arm, room-scale travel drives walking, facing is inferred); separate body/leg trackers are not required. Detailed locomotion, per-action gestures and UI behavior remain for the dependent decisions.

Steam Frame support means playing on the Windows PC streamed to Steam Frame through SteamVR/OpenXR, not native execution on the headset. V1 should bind the Steam Frame's native OpenXR controller profile and retain generic OpenXR bindings as fallback.

Research found no single open-source library that supplies the full action mapping, remapping, locomotion and avatar solution. The project already uses Silk.NET.OpenXR and has Steam Frame profile support for the menu pointer; the missing work is game-specific gameplay mapping and avatar behavior, not all OpenXR plumbing. The local research artifact `artifacts/research/vr-controls-library-survey.md` compares source-backed references and algorithms: analytic two-bone IK for arms, heuristic/stabilized body yaw, procedural walking from movement, and velocity/collision-gated swing recognition. Vivecraft, Godot XR Tools and VRExpansionPlugin are references rather than drop-in dependencies for this C# mod. No implementation approach or thresholds are locked by this decision.

Mod-added gameplay actions do not inherit the vanilla-action guarantee; decide their V1 scope separately. This does not exclude stock UI or settle support for mod-provided UI, which remains under `V1 menus and dialogs`. No game/build/tests were run, and no implementation changes were made.

User input: All vanilla actions should offer two methods in VR:
* native vr controls (swinging arm to mine, slash to attack, etc.)
* Controller bindings in case the user wants a more relaxed experience
