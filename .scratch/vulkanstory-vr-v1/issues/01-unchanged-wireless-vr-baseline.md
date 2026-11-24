# 01: Establish the unchanged wireless VR baseline

**What to build:** Reproduce the existing VulkanStory stereo world on the wireless Steam Frame without changing its renderer. Produce a repeatable baseline and determine whether the target setup can verify Native Cadence. Follow the [V1 specification](../../../docs/vulkanstory-vr-v1-spec.md).

**Blocked by:** None (can start immediately).

**Status:** done

- [ ] With explicit authorization, use an isolated install of the official game, the existing VulkanStory bootstrap, and the approved disposable save copy. Leave the working VSVR installation intact.
- [ ] Record the unchanged revision, package, exact game profile, PC/GPU and driver, runtime and headset versions, wireless configuration, active refresh mode, and recommended and actual eye dimensions separately for both eyes.
- [ ] Fix the dense village and lighter open viewpoints, starting conditions, and repeatable head-turn procedure. Demonstrate a stock world in the headset and normal save and exit.
- [ ] Record whether supported 90 Hz and 120 Hz modes are available and whether compositor plus stream or headset evidence can distinguish fresh delivery from repeats. Report unsupported or unverified conditions and baseline disparities explicitly; neither PC submission counts nor an unmatched baseline establish a V1 pass.
