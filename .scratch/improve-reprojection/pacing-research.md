# Half-rate pacing: Windows SteamVR OpenXR → wireless Steam Frame

**Recommendation:** Let SteamVR pace the app through `xrWaitFrame`. For deliberate half-rate, prefer the user's per-app throttle if available. Do not add an app sleep, fixed FPS cap or alternate-frame skip to trigger smoothing. This is an engineering inference, not a Valve prohibition: a cap limits submissions but cannot negotiate compositor timing or require synthetic frames. Half-rate means 45 app frames/s at 90 Hz, not a 45 Hz panel.

## What can request half-rate?

- **Live OpenXR request:** No supported exact 1:2 request found for this path. [Khronos `XR_EXT_frame_synthesis`](https://github.com/KhronosGroup/OpenXR-Docs/blob/main/specification/sources/chapters/extensions/ext/ext_frame_synthesis.adoc) defines `XR_FRAME_SYNTHESIS_INFO_REQUEST_RELAXED_FRAME_INTERVAL_BIT_EXT` only as a hint; the runtime may choose any interval. [Valve's Frame reprojection limitations](https://partner.steamgames.com/doc/steamhardware/steamframe/reprojection) explicitly say `layerFlags` is ignored, including that bit. [`XR_FB_display_refresh_rate`](https://github.com/KhronosGroup/OpenXR-Docs/blob/main/specification/sources/chapters/extensions/fb/fb_display_refresh_rate.adoc) requests a display rate, not a divisor. Valve's [OpenVR `ForceInterleavedReprojectionOn`](https://github.com/ValveSoftware/openvr/blob/master/headers/openvr.h) is not an OpenXR entry point or evidence of wireless support.
- **Developer default and manual control:** [Valve's Frame preferences](https://partner.steamgames.com/doc/steamhardware/steamframe/vrpreferences) document `steam_frame.preferHalfFramerate` in packaged `vrpreferences.json`, read at install or SteamVR startup, not a live command. Users override it under **VR Settings → Video → Per-Application Video Settings → Frame Limit / Throttling Behavior**. Motion Smoothing is separate: Valve's example pairs 90 Hz and a 45 FPS limit with smoothing **off**.
- **Scope:** [Valve distinguishes PC streaming from standalone](https://partner.steamgames.com/doc/steamframe). The preferences page covers OpenXR but does not explicitly promise that Windows SteamVR reads that default for a wirelessly streamed title or exposes identical controls. [Desktop SteamVR documents per-app throttling overrides](https://steamcommunity.com/games/250820/announcements/detail/3046089750386056564); that alone does not establish availability on this connection.

## Automatic behavior

[Valve's Frame guide](https://partner.steamgames.com/doc/steamhardware/steamframe/reprojection) distinguishes always-on late spatial reprojection from optional user-enabled Motion Smoothing. Depth, motion vectors and player delta poses improve reconstruction; [Valve's standalone criteria](https://partner.steamgames.com/doc/steamhardware/steamframe/compat/perf_criteria) explicitly say submitting depth and vectors does not automatically throttle the app.

[Generic SteamVR smoothing](https://steamcommunity.com/games/250820/announcements/detail/1705071932992003492) can engage when deadlines are threatened, synthesizing one or even two frames per rendered frame. [Always-On](https://steamcommunity.com/games/250820/announcements/detail/1697188731123965860) historically forced half-rate. These are not guarantees of wireless Frame activation, thresholds, sustained 1:2 pacing or where synthesis runs.

## Half-Life: Alyx standalone — reported 36 FPS at 72 Hz

[Valve's standalone update](https://store.steampowered.com/news/app/546560/view/679635225181947033) confirms an ARM64 port, standalone foveated rendering and depth reprojection for lower frame rates. The [October update](https://steamcommunity.com/games/546560/announcements/detail/683016729753819795) mentions native Frame stencil tagging for reprojection quality. Neither specifies a rate or pacing mechanism.

The user's corrected observation of **36 FPS at 72 Hz** is exact half-rate (27.78 ms per fresh frame). It does not establish how Alyx selects that cadence, whether Motion Smoothing is active, or whether a Windows OpenXR app can select the same pacing while streaming.

## What can be observed?

- [Khronos frame loop](https://github.com/KhronosGroup/OpenXR-Docs/blob/main/specification/sources/chapters/rendering.adoc): `xrWaitFrame` provides runtime pacing. Compare `predictedDisplayPeriod`, successive `predictedDisplayTime` deltas and actual submission intervals against independently known refresh. The predicted period is for app-generated frames and may differ from panel cadence. Around 22.2 ms at 90 Hz suggests half-rate; it does not prove synthesis or delivery. `shouldRender` is not a smoothing indicator.
- [Valve Frame diagnostics](https://partner.steamgames.com/doc/steamhardware/steamframe/debugging): yellow graph samples span one to two refresh intervals. Where available, compare CSV `fps` (app submissions), `refresh(Hz)`, `throttle` and `reprojected`. A limit can come from the user or smoothing; reprojection can also mean missed deadlines. The docs do not establish that headset telemetry measures the Windows app directly during streaming. Neither source alone verifies what arrived over wireless or what the wearer saw.
