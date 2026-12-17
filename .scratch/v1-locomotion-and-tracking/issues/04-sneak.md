# 04: Sneak by crouching or holding a button

**What to build:** Activate stock sneak with either input and show a subtle shaded border while sneaking. See [standing height and crouch references](../references.md#facing-turning-and-crouch).

**Blocked by:** [02: Lean and follow ground elevation](02-lean-and-elevation.md)

Status: resolved

- [ ] Estimate the highest stable standing height each VR session without prompting or carrying height across sessions. Ignore brief peaks and never lower the estimate during a sustained crouch.
- [ ] Expose separate tuning settings. By default enter physical sneak at a 20 cm drop and release within 10 cm of standing. Between thresholds retain the previous physical state.
- [ ] The remapped held button works even when starting crouched before standing height is known. On actual sneak, start at stock sneak eye height and apply only subsequent physical height changes one-to-one. Restore current tracked height on exit.
- [ ] In either release order, sneak and its border remain active until both sources clear. Physical travel remains possible while sneaking.
