# Rendering optimizations to upstream

Start with the format-name and stencil-state changes, then the render-target format cache. These are small CPU-side changes with no XR dependencies. Treat the larger pass and pipeline reuse changes as separate proposals, and get desktop allocation and frame-time measurements before presenting any of them as a speedup.

## Baseline and evidence

This compares the fork's `rewrite` at `b1938c1` with upstream's [`rewrite` at `f6bb8db`](https://github.com/KillerPixelCrew/VulkanStory/commit/f6bb8db756c92c2cb0a96650ce0afbd7de157a61). Upstream's tip is also the merge base: `git rev-list --left-right --count f6bb8db...b1938c1` reports **0 upstream-only and 13 fork-only commits**. Use `git diff f6bb8db b1938c1 -- <path>` to see both versions of each linked source. This is a comparison against the upstream default branch, not a survey of other upstream branches or open PRs.

## Portable CPU-side changes

| Priority | What changed | Upstream recommendation |
| --- | --- | --- |
| 1 | Format classification uses `Enum.GetName` instead of formatting `Format` with `ToString()` in [VulkanResources](../src/VulkanStory.Render.Vulkan/Core/VulkanResources.cs#L436) and the [bindless texture table](../src/VulkanStory.Render.Vulkan/Core/BindlessTextureTable.cs#L561). | Small first PR. Verify that unnamed enum values still take the same classification path. |
| 1 | A typed [StencilStateKey](../src/VulkanStory.Render.Vulkan/Core/StencilStateKey.cs#L6) replaces boxed stencil equality in [pipeline state](../src/VulkanStory.Render.Vulkan/Core/PipelineState.cs#L393) and [native pipeline selection](../src/VulkanStory.Render.Vulkan/VulkanDevice.Native.cs). | Small first PR or pair it with format classification. Check that the key distinguishes the same stencil states as before. |
| 2 | The [render-target manager](../src/VulkanStory.Render.Vulkan/Core/RenderTargetManager.cs#L896) reuses the last two declared target-format sets and compares against a stack span in [pipeline state](../src/VulkanStory.Render.Vulkan/Core/PipelineState.cs#L174). | Standalone PR. Exercise repeated and alternating render targets, plus format changes. |
| 3 | [Celestial](../src/VulkanStory.Game/GameGraphicsAdapter.Celestial.cs#L49) and [entity](../src/VulkanStory.Game/GameGraphicsAdapter.Entities.cs#L289) draws reuse blend arrays via [render state](../src/VulkanStory.Game/StatedRenderState.cs#L189). [Final composition](../src/VulkanStory.Game/GameGraphicsAdapter.FinalComposition.cs#L41) and [celestial draws](../src/VulkanStory.Game/GameGraphicsAdapter.Celestial.cs#L55) also use stack-backed spans for temporary texture and read-ID lists. | Good allocation candidates. Check that shared arrays aren't mutated and that no consumer retains a temporary view. |
| 3 | [Native pipeline selection](../src/VulkanStory.Render.Vulkan/VulkanDevice.Native.cs#L198), [chunk draws](../src/VulkanStory.Game/GameGraphicsAdapter.Chunks.cs#L96), and the [mesh pass](../src/VulkanStory.Game/GameGraphicsAdapter.NativeMeshPass.cs) reuse request objects. The pipeline cache-miss path [copies a reusable description](../src/VulkanStory.Render.Vulkan/VulkanDevice.Native.cs#L304). | Measure separately from the simpler changes. Audit ownership: a subsequent draw must not mutate a cached key or an in-flight request. Port coupled call sites together. |
| 4 | The [native mesh pass](../src/VulkanStory.Game/GameGraphicsAdapter.NativeMeshPass.cs#L126) caches pass names and uses a [direct declaration path](../src/VulkanStory.Render.Vulkan/Core/RenderTargetManager.cs#L337) with the [pass recorder](../src/VulkanStory.Render.Vulkan/Graph/PassRecorder.cs#L70). The [frame graph](../src/VulkanStory.Render.Vulkan/Graph/FrameGraph.cs#L143) reuses raster `PassSignature` rows. | Keep these together for frame-graph review. They change declaration and signature lifetimes and remove `IsCurrentDeclaration`; verify that pass reuse still invalidates correctly when attachments or reads change. |

## Separate follow-ups

- **CPU occlusion pyramid:** [OcclusionDepth](../src/VulkanStory.Render.Vulkan/Culling/OcclusionDepth.cs#L350) reduces the pyramid row by row. It's a candidate independently of the stereo raw-depth path. Compare every mip against the old implementation, including odd dimensions and one-pixel-wide or one-pixel-high inputs.
- **SSAO shader cleanup:** [ssao.glsl](../shaders/native/ssao.glsl#L175) folds the tap clamping into the position and normal sample coordinates. Take only the tap cleanup, not `positionDepthTaps` or `compactPositionDepth`. Low priority without evidence of simpler compiled shader code or lower GPU time.
- **Host-cached readback:** The [allocator](../src/VulkanStory.Render.Vulkan/Core/VulkanAllocator.cs#L140) and [readback manager](../src/VulkanStory.Render.Vulkan/Transfer/ReadbackManager.cs#L57) change the memory-type preference for readback arenas. Benchmark this separately on different GPU memory architectures; check fallback memory types and non-coherent readback behavior. The benefit is not established by the fork's measurements.

## Keep with the VR renderer

Do not submit XR variable-rate shading ([foveation](../src/VulkanStory.Render.Vulkan/VulkanDevice.XrFoveation.cs), [pipeline cache](../src/VulkanStory.Render.Vulkan/Core/PipelineCache.cs#L1060)), [masked god rays](../src/VulkanStory.Render.Vulkan/VulkanDevice.GodRayMask.cs), stereo [compact SSAO depth](../src/VulkanStory.Game/GameGraphicsAdapter.AmbientOcclusion.cs#L201), or [shared stereo shadows](../src/VulkanStory.Game/GameRenderSession.OpenXrShadows.cs) as desktop optimization PRs. Their implementation is tied to stereo resources or eye-space work. Likewise, keep [stereo raw-depth readback](../src/VulkanStory.Render.Vulkan/VulkanDevice.Readback.cs#L37), [per-eye occlusion bounds](../src/VulkanStory.Game/Performance/TerrainOcclusionCull.cs#L32), [per-eye OIT](../src/VulkanStory.Game/GameGraphicsAdapter.Oit.cs#L14), and the [workspace](../src/VulkanStory.Game/GameGraphicsAdapter.FrameWorkspace.cs) and [framebuffer](../src/VulkanStory.Game/GameGraphicsAdapter.DefaultFramebuffers.cs) changes out of the portable slices.

## What the profiling supports

One wireless OpenXR A/B trace showed busiest-thread allocation falling from **21.2 to 15.5 MB/s** and Gen 0 collections from **25 to 21**. Total GC pause time went from **353.7 to 360.0 ms** and submission FPS was effectively unchanged (**88.833 to 88.850**). The candidate included VR changes, so this is not evidence that any individual slice improves desktop performance. Source: local `artifacts\vr-v1-candidate\renderer-allocation-wireless-ab\trace-summary.txt` (ignored and subject to cleanup).

Local god-ray timing logs under `artifacts\vr-v1-candidate` show lower medians in the B runs (0.891–0.908 ms versus 0.948–0.967 ms), but do not identify which arm enabled the mask. They don't establish a benefit from the mask. No new runtime measurements were taken for this report.

## How to qualify the PRs

1. Port the small format/stencil changes and render-target cache first. Compare desktop baseline and candidate captures using the same isolated disposable world save in the silent, hidden headless harness. For pass reuse, also compare `plan_hits`, `plan_misses`, and `native_passes`; investigate changed counts rather than assuming they indicate a win.
2. Measure each standalone slice in repeated baseline/candidate and candidate/baseline runs with the same scene and settings. Report allocation rate, GC pause time, and CPU/GPU frame time. An allocation reduction is useful evidence on its own; don't describe it as an FPS gain.
3. If an upstream reviewer wants the deeper changes, split request-object reuse from frame-graph reuse so ownership and invalidation can be evaluated independently. Keep the CPU occlusion, SSAO, and readback changes separate from those PRs.
