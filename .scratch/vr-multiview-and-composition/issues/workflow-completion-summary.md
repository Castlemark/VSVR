# VR multiview and composition

**Status:** Tickets 01-09 resolved. Re-review of `8cb57bd` found no blockers.

## Delivered

- **Multiview:** Eligible terrain, animated entities and mod meshes draw once for both eyes. Each eye retains its own visibility, projection and temporal history. Incompatible draws replay in order.
- **Direct Composition:** Menus, gameplay and overlays render into OpenXR-owned eye images without a separate final flip or copy. Output remains **sRGB SDR**; linear and HDR output were deferred.
- **Recovery:** Fixed the player body obstructing the startup camera. Missing right-eye terrain now withholds the incomplete pair and switches subsequent frames to ordered replay.

## Verified

- **GPU captures** confirmed shared terrain, entity and mod draws and no finished-image transfers into the eyes in menus, gameplay or replay.
- **Simulated stereo** verified a moving trader crossing an occluder, unequal eye sizes, independent TAA histories, mod ordering and 38 UI checks. After an injected missing pool, all five subsequent pairs submitted successfully.
- **Headset:** The user confirmed orientation, color, depth, transparency, motion, gaze and UI alignment on `0c680de`. The approved disposable world averaged **90.77 submissions/s**, **7.839 ms GPU** and **4.586 ms render-thread dispatch**. The comparison did not establish a speedup.
- **Deployment:** The final Windows package was built, installed and hash-verified. Later fixes were tested in simulation, not on the headset.

## Caveats

- The first simulated loading pair still showed darkness on the left and sky on the right. Faint shading on the synthetic occluder remains unexplained.
- The generic harness failed its staged-mod check on the normal installation. Verification relied on individual captures and submission receipts. See [ticket 08](08-headset-verification.md) and [ticket 09](09-startup-eye-obstruction.md).
