# 03: Walk naturally alongside joystick travel

**What to build:** Combine Room-scale Movement and stick travel without leaving the body behind after a real step. See [step detection evidence and limits](../references.md#physical-movement-and-leaning).

**Blocked by:** [01: Move with the joystick, jump and sprint](01-joystick-travel.md), [02: Lean and follow ground elevation](02-lean-and-elevation.md)

Status: claimed
Worktree: C:\Users\Marc\Git\vs-loco03

- [ ] Use adaptive physical step detection and sustained horizontal travel with distinct start and stop criteria. Walking requires neither arm swing nor extra trackers or neural inference.
- [ ] Reduce the effective Lean Distance toward zero while walking. A recognized 60 cm step in open space with the default allowance ends near 60 cm, not 40 cm. Restore the allowance around the new upright stance without shifting the view.
- [ ] Physical and joystick travel combine once under stock physics. Stick travel alone preserves a held lean. Jump and sprint remain available while walking.
- [ ] For later headset tuning, compare single slow and sideways steps, fast bends and crouch-walking for drift, residual lean, response delay and CPU cost. Do not treat treadmill results as gameplay accuracy.
