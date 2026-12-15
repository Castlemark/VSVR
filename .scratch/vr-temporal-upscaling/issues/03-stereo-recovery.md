# 03: Recover from interrupted reconstruction

**What to build:** Keep both eyes consistent when settings or scene changes interrupt history or one eye fails during reconstruction.

**Blocked by:** 02

**Status:** claimed

Worktree: C:\Users\Marc\Git\vs-sr03

- [ ] Stereo captures show fresh history after incompatible session, world, projection, size, provider or quality changes, and continuity on stable pairs.
- [ ] Inject right-eye failure after left-eye success. Log the cause and reject both histories. Never submit mixed views or advance the world twice.
- [ ] If no coherent native pair is available, drop the failed pair. Verify the next pair renders natively, with unchanged desktop settings and no stale images when reconstruction resumes.
