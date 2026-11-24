# 02: Render at each eye's Recommended Eye Size

**What to build:** Deliver the stock world to each eye at that eye's Recommended Eye Size through VulkanStory's existing XR and Vulkan rendering path. Follow the [V1 specification](../../../docs/vulkanstory-vr-v1-spec.md).

**Blocked by:** [01: Establish the unchanged wireless VR baseline](./01-unchanged-wireless-vr-baseline.md).

**Status:** done

- [ ] Verify that eye rendering and projection submission use each eye's exact recommended width and height, including a focused asymmetric-extent check.
- [ ] Verify correct eye order, per-eye projection, color, and depth-dependent output; both eyes use a coherent world state and the same predicted display time.
- [ ] Reject unsupported extents explicitly without clamping, falling back to a common size, or scaling from a smaller render. Preserve correct image ownership, release, and cleanup.
