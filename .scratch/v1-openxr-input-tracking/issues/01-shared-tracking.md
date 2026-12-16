# 01: Drive the Menu Pointer from shared tracking

**What to build:** Keep the existing left-hand Menu Pointer working from the same current tracking data available to gameplay, even when no panel is visible.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] Reuse OpenXR and controller-pose sampling. The game input bridge receives one coherent sample per frame with time, reference space, headset pose, both hands' aim and grip poses, active profiles and available controls.
- [ ] Position and orientation report validity and tracking independently. Losing one pose never substitutes stale data or suppresses unrelated valid input.
- [ ] Left-hand hover, click, secondary action and scroll still work on supported panels. Closing all panels does not stop tracking updates.
- [ ] Losing aim, focus or target ownership mid-press or drag cancels it without activation or drop. Recovery while held requires release and a fresh press.
- [ ] For deferred bridge verification, replay loss and recovery during a drag and check delivered UI events and the other hand's continuing samples.
