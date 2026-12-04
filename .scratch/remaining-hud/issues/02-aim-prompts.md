# 02: Show stock Aim Prompts beside the crosshair

**What to build:** Show stock action hints and block or entity name and information beside the crosshair so the player can read what they are targeting without refocusing.

**Blocked by:** [01: Show the stereo gameplay crosshair](01-stereo-crosshair.md).

**Status:** claimed

**Worktree:** `C:\Users\Marc\Git\VulkanStoryVR-remaining-hud-02`

- [ ] Stock action hints and block or entity information update as the target changes and respect their individual stock visibility rules.
- [ ] Prompts share the hit's stereo depth with the reticle. They do not appear on a miss or shift to a different depth for a near or off-screen hit.
- [ ] Prompts do not appear when a dialog takes over aiming, during Pause and nested settings, while loading, or at the front end. They do not add pointer targets or change desktop behavior.
- [ ] Verify prompt content, disparity, target changes, and suppression in the final composed stereo output.
