# 08: Recover from headset tracking loss

**What to build:** Keep usable controls working through partial tracking loss without blind movement or a jump on recovery. See [tracking loss decisions](../references.md#tracking-loss) and [OpenXR signal validity](../references.md#physical-movement-and-leaning).

**Blocked by:** [03: Walk naturally alongside joystick travel](03-room-scale-walking.md), [06: Snap turn around the head](06-snap-turn.md)

Status: claimed
Worktree: C:\Users\Marc\Git\vs-loco08

- [ ] With headset position unavailable but orientation valid, suspend physical travel. Looking around and valid controls, including joystick movement, still work.
- [ ] Losing headset orientation fades the view to black and suspends VR travel and turning. When orientation returns, resume only capabilities supported by valid tracking.
- [ ] Treat the first recovered position as a new physical reference at the current in-game location. Preserve joystick travel made during the gap without replaying missed steps or turns.
