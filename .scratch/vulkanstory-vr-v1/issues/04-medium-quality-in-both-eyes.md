# 04: Show the Medium Quality Profile in both eyes

**What to build:** Show the agreed stock world effects in both eyes while retaining desktop setup, HUD, menus, save, and exit. Follow the [V1 specification](../../../docs/vulkanstory-vr-v1-spec.md).

**Blocked by:** [01: Establish the unchanged wireless VR baseline](./01-unchanged-wireless-vr-baseline.md).

**Status:** done

- [ ] Inventory and pin the stock world graphics settings for the exact build. Set Medium where available, enable on/off world effects, and record exact values otherwise. Keep dynamic resolution, upscaling, frame generation and Application-side Foveation out of the acceptance profile.
- [ ] Verify the selected effects and stock content in both eyes, including visible entities, held items, world-space effects, SSAO and native-resolution anti-aliasing where selected. Report an unsupported required effect as a blocker, not as a preset downgrade.
- [ ] Demonstrate that UI remains desktop-only, that no world projection is submitted while the world view is inactive, and that the player can save and exit normally.
