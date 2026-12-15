# 03: Recover from interrupted reconstruction

**What to build:** Keep both eyes consistent when settings or scene changes interrupt history or one eye fails during reconstruction.

**Blocked by:** 02

**Status:** resolved

- [x] Stereo captures show fresh history after incompatible session, world, projection, size, provider or quality changes, and continuity on stable pairs.
- [x] Inject right-eye failure after left-eye success. Log the cause and reject both histories. Never submit mixed views or advance the world twice.
- [x] If no coherent native pair is available, drop the failed pair. Verify the next pair renders natively, with unchanged desktop settings and no stale images when reconstruction resumes.

## Comments

Passed the 13-pair recovery check on the integrated candidate using the approved disposable save. Evidence: artifacts/runs/sr04-recovery.
