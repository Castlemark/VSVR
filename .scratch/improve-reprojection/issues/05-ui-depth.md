# 05: Keep UI depth aligned

**What to build:** Keep the Gameplay HUD, Dialog Workspace, Pause Panel, Menu Panel and loading screens at their visible stereo distances during reprojection.

**Blocked by:** 03

**Status:** claimed

Worktree: C:\Users\Marc\Git\VSVR-reproject-05

- [ ] Panel composition and simulated XR tests exercise front end, loading, gameplay, dialogs, pause and return to the unobstructed world in both eyes.
- [ ] Check outgoing depth against final visible surfaces, including a nearby panel over distant scenery. Keep uncovered world depth correct and remove stale panel depth when the panel closes.
- [ ] When composition cannot supply matching depth, omit invalid inputs and dependent metadata, report the limitation and preserve valid color. Verify recovery on the next valid frame without leaking data across eyes or views.
