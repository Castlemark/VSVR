# 04: Edit and recall Controller Layouts

**What to build:** Let players remap common actions using the Menu Pointer and automatically recover their own Controller Layout when returning to a controller type.

**Blocked by:** 02: Choose and save the Primary Hand; 03: Report common stock actions

**Status:** ready-for-agent

- [ ] In-game settings show defaults and unbound actions. Assigning, replacing and clearing compatible controls changes reported actions and persists after restart.
- [ ] Identify an identical binding in the same context and require confirmation before replacing it. Declining leaves both assignments intact.
- [ ] Each controller type starts with compatible defaults and recalls its own edits. Show unavailable assignments without deleting them. Switching profiles cancels affected held actions.
- [ ] Changing Primary Hand never mirrors a layout. Remapping a trigger cannot remove or duplicate the reserved Menu Pointer click.
- [ ] For deferred bridge verification, remap Jump, switch to a different controller type, edit it, then return and reload. Check both layouts' independent action reports and settings access.
