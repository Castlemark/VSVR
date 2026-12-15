# 01: Direct Composition for the Menu Panel

**What to build:** Present the Menu Panel and Menu Pointer directly in each OpenXR eye image without changing their appearance or alignment.

**Blocked by:** None (can start immediately)

**Status:** resolved

- [ ] A GPU capture shows the final menu draw targeting each eye's acquired, ready swapchain image through a non-owning view, without a finished-image flip or copy.
- [ ] Both eyes show upright text, aligned pointers and baseline SDR brightness with exactly one sRGB encoding.
- [ ] Separate swapchains retain their Recommended Eye Sizes. Release and teardown respect runtime image ownership; failure in either eye submits no stereo projection and leaves no acquired image stranded.
- [ ] Without a directly renderable sRGB SDR format, XR initialization reports the problem instead of selecting a copy or alternate color mode.

## Comments

Implementation reviewed and compiled. Runtime acceptance deferred to 08 by agreement.
