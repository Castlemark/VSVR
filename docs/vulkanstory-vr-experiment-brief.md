# VulkanStory VR experiment: starting brief

Date: 2026-11-21  
Status: discussion input for Grill with Docs, not an approved spec or ticket set.

## 1. Purpose

Determine whether extending VulkanStory can deliver a significant, repeatable
PCVR performance improvement over the optimized VSVR OpenGL renderer, while
preserving full recommended eye resolution, the selected stock shadow quality
and an agreed set of visual features.

This is an experiment, not a decision to replace VSVR. A negative result is
useful if it identifies the limiting work and avoids an expensive renderer port.

Use this document to decide a spec, acceptance criteria and bounded tickets.
Recommendations below are starting positions. Open questions are intentional;
they must not silently become implementation requirements.

## 2. Direction already agreed

- Work in a **separate repository from VSVR**, preferably a fork of VulkanStory.
- Use a dedicated VR experiment branch inside that fork.
- **Reuse VulkanStory's bootstrap and deployment model.** Do not invent a
  different launcher or try to turn it into an ordinary VSVR mod ZIP.
- Keep the existing VSVR repository, accepted installation and GL renderer as
  the working baseline and rollback option.
- Treat forking/extending/contributing as permitted for planning purposes.
  Applicable source and dependency permissions still need to be established
  before code reuse or redistribution; this brief is not a license grant.
- Allow upstream synchronization. Keep experiment changes isolated and avoid
  unrelated engine, window, shader or gameplay rewrites.

Creating a document does not authorize repository creation, publishing, author
contact, installation, game launches or runtime-setting changes. Those actions
belong to the subsequent approved workflow.

## 3. Core hypothesis and alternatives

**Primary hypothesis:** VulkanStory's owned resource and command model, extended
with correct shared-shadow stereo and exact eye sizing, can outperform VSVR at
equivalent quality without unacceptable pacing, latency or compatibility costs.

Possible outcomes:

| Outcome | Interpretation |
|---|---|
| Meaningful matched improvement | Continue the Vulkan experiment and broaden validation. |
| GPU improvement but flat throughput | Investigate measured headroom/latency; do not call it an FPS gain. |
| Better feature coverage but no performance gain | Consider a feature project separately from the performance hypothesis. |
| Comparable or worse performance | Stop or park migration; retain findings and VSVR. |
| Cannot establish quality/lifetime equivalence | Benchmark is not a valid migration comparison; resolve the gate or stop. |

Neither Vulkan itself nor a new frame graph guarantees a gain. Better
performance could come from changed batching, culling, shaders or ownership;
record those changes so they are not attributed solely to the API.

## 4. Starting points and evidence

### VulkanStory

- Upstream: [KillerPixelCrew/VulkanStory](https://github.com/KillerPixelCrew/VulkanStory).
- Reviewed branch: `rewrite`.
- Reviewed commit: `f6bb8db756c92c2cb0a96650ce0afbd7de157a61`.
- Reviewed game profile: Vintage Story 1.22.7, Windows x64, .NET 10.
- Bootstrap: early `hostfxr.dll` proxy/startup hook, native Vulkan backend,
  SDL3 window routing and exact game-file profiles.

These identify the research baseline, not a requirement to ignore later
upstream fixes. Record and review the actual starting commit before creating
the experiment branch.

### VSVR comparison baseline

- Optimized integration commit: `556a96fadc2daa66b0d07fbc608044c561afe065`.
- Candidate lean ZIP hash:
  `FE214E418552BD53296B20143B5287A29C6F091E54492ABB569C41B8FC231BF2`.
- The accepted installed ZIP is a different artifact. Do not silently substitute
  it for the optimized comparison build or promote the candidate merely to
  conduct the experiment.

Latest completed preset sweep on that optimized build:

| Shadows | Successful submissions / 60 s | Submissions/s |
|---|---:|---:|
| Off | 4,882 | 81.37 |
| Low | 4,360 | 72.67 |
| Medium | 3,899 | 64.98 |
| High | 3,837 | 63.95 |
| Very High | 3,672 | 61.20 |

Conditions: recommended 3504 x 3504 per eye, view distance 196, SSAO off,
quarter bloom. One completed sample per preset; interrupted/discarded runs
excluded.

These are context, **not** a ready-made Vulkan A/B baseline. They do not measure
displayed FPS, compositor pacing or run-to-run variance. New migration
comparisons need contemporaneous fixed-preset controls.

## 5. Source findings that shape the experiment

The [source-level integration assessment](vulkanstory-integration-assessment.md)
contains pinned references and limitations.

| Finding | Consequence for a fork |
|---|---|
| VSVR native GL/WGL imports trigger VulkanStory's active scanner | Do not install VSVR unchanged alongside it or bypass the scanner to pretend compatibility. |
| VSVR borrows a real WGL context | Its GL owners cannot become Vulkan owners merely through managed-call translation. |
| VulkanStory already owns its XR frame loop internally | Start by extending that owner, rather than importing a second VSVR XR runtime. |
| Reviewed public mod-pass API lacks eye/XR frame data | Define an internal eye/frame contract in the fork where needed. A fork can change internals; this is engineering work, not an impossibility. |
| Current stereo loop repeats shadow stages per eye | Sharing shadow production is a candidate first improvement and preserves an existing VSVR advantage. |
| XR extent is common and may be clamped | Implement exact per-eye dimensions or explicit rejection; do not silently downscale. |
| Current output path blits and copies into XR images | Measure before proposing direct composition; eliminating a transfer is a separate increment. |
| Mesh handles/revisions and deferred retirement exist | Use the backend's owned-resource model; validate all relevant deletion paths instead of carrying GL VAO assumptions over. |
| Native bloom/OIT/liquid paths exist | Compare their quality and work; do not assume missing effects or exact parity. |
| No matched VR speed comparison was found | Capability and architectural feasibility are not performance evidence. |

Ordinary-mod coexistence and a native fork are different strategies. The known
coexistence conflicts do not prohibit a fork that deliberately owns the backend
and exposes the necessary contracts.

## 6. Proposed first-slice boundaries

Recommended first slice:

1. Establish a reproducible, unchanged VulkanStory baseline with one XR owner.
2. Verify exact eye sizing, color transfer, poses and normal save/exit behavior.
3. Implement shared shadow production only after its producing/receiving
   contracts are understood.
4. Compare against VSVR with an explicitly agreed feature/quality subset.

Do **not** start by porting all VSVR patches. Select behavior to preserve, not
files to transplant.

Proposed initial exclusions:

- A separate DirectX backend.
- New bootstrap/window/deployment infrastructure.
- A second XR session or frame pump.
- Multiview, GPU-driven rendering and a frame-graph rewrite.
- Eye-resolution reduction, foveation, upscaling or frame generation.
- Reduced shadow-map size/filter quality or stale update cadence.
- New controller/UI/entity feature work bundled into performance tickets.
- Arbitrary render-mod compatibility.
- Desktop FOV/resolution-scaling changes during matched comparisons.
- Repeating closed VSVR desktop-omission, wait-overlap or allocation-only
  experiments without a materially different hypothesis.

Exclusions are proposed scope controls, not permanent product decisions.

## 7. Invariants to carry into the spec

### Single-owner XR lifecycle

- One owner for session/events, predicted display time, view location, acquired
  images, render submission, release and cleanup.
- Eye-specific pose/FOV data are explicit. Per-frame data are not overwritten
  midway through the stereo pair by unrelated callbacks.
- Reference-space changes and session loss have defined behavior.
- No additional buffered-frame/late-pose strategy is assumed in the first slice.

### Exact size and stock quality

- Use each eye's runtime recommendation, including asymmetric recommendations.
- Reject unsupported sizes explicitly rather than silently substituting smaller
  targets.
- The in-game shadow preset remains authoritative.
- Preserve the selected view distance/LOD, lighting and material settings.
- Temporal reconstruction, frame generation and quality reductions are not
  acceptable substitutes for equal-work comparison.

### Shared shadows

- Producing geometry, atlas, animation time and relevant light inputs are
  coherent for the logical frame.
- Coverage includes both eyes and all required caster families.
- Depth images, cascade transforms and bindings survive until both receivers
  finish; graph load/store/aliasing decisions must preserve them.
- Receiver transforms and eye-dependent uniforms remain fresh per eye.
- When shadows are active, instrument generation per active cascade/logical
  frame; establish which stock callbacks are genuinely producers before defining
  the exact expected count. Shadows Off must not be treated as a generation case.
- Skipping the second eye's stage is not proof that coverage, callbacks or
  resource state are correct.

### Updates and resources

- Define once-per-frame updates separately from per-view rendering.
- Zero delta time is not a contract for arbitrary callback side effects.
- Mesh mutation/disposal and GPU retirement are explicit.
- Faults must not return success-shaped evidence or destroy in-flight resources.
- Save, exit and rollback are normal verified paths, not forced termination.

## 8. Feature parity: agree before comparing

The first performance comparison needs equivalent visible work. VulkanStory may
render features absent from current VSVR; conversely, VSVR's quarter bloom and
OIT arrangement may differ from its native Vulkan equivalents.

| Feature | Decision needed |
|---|---|
| Terrain and per-eye visibility | Same world coverage, view distance and LOD; document culling differences. |
| Shadows | Same stock preset, producing coverage/filter behavior and receiver appearance. |
| Liquids/OIT | Agreed contributor set, depth handling, blend/resolve behavior. |
| Sky/clouds/celestial | Equivalent enabled features and visual settings. |
| Particles | Agreed types/count policy; update once and render per view. |
| Bloom/FXAA/godrays | Match appearance/work or document and separately measure differences. |
| SSAO | Recommended off initially; current VSVR comparison route rejects active SSAO. |
| Entities/first-person/UI | Decide how to avoid unfair additional workload, without affecting shared shadows or gameplay preparation. |
| Input/interaction | Decide minimum usability needed for a headset test; do not assume a full input port is prerequisite to renderer measurement. |
| Desktop output | Specify spectator/mirror requirement; neither baseline silently omits extra work. |

Cross-API bitwise pixel equality is not assumed. The spec must define acceptable
image/depth differences, temporal behavior and headset review criteria.
Higher feature coverage can be valuable, but must not be mixed into an
equal-quality performance claim.

## 9. Proposed stage gates, not tickets

| Stage | Deliverable | Go/no-go |
|---|---|---|
| A. Repository/provenance setup | Pinned upstream/experiment commits, permissions position, build/deploy/rollback plan | No code-reuse or runtime ambiguity. |
| B. Unmodified Vulkan baseline | Reproducible package, profile/driver/runtime identity and source-mapped XR flow | No need to disable compatibility checks or run two owners. |
| C. Exact eye contract | Per-eye dimensions, formats, poses and clean lifecycle evidence | Correct eye image/transfer and normal exit; no silent scaling. |
| D. Shared-shadow proof | Producer/consumer/lifetime design and focused validation | Both eyes retain coverage and all supported presets retain semantics. |
| E. Representative comparison | Repeated fixed-preset full-resolution controls and candidate runs | Meaningful gain beyond variability with agreed quality and pacing. |
| F. Expansion decision | Evidence-based next scope or stop decision | No broad port merely because Vulkan is now running. |

Dependencies: A -> B -> C -> D -> E -> F. A source/design proof may be developed
without launching B, but deployment and comparison gates cannot be skipped.

Native fixture boundaries and resource/error tests should be chosen with the
spec. A clear-only XR canary proves capability, not renderer performance.

Direct XR composition is a **possible later stage**, only if the current transfer
cost is measured and its removal preserves color, attachment lifetime and output.
Multiview is another later hypothesis, not a prerequisite to establish whether
the initial fork is worth continuing.

## 10. Measurement contract to decide

### Recommended structure

- Pin game, backend, build profile, GPU driver, XR runtime and package hashes.
- Use the same authorized disposable-world scenario and unchanged stock settings.
- Record warm-up/measurement intervals and allow normal head movement under an
  agreed protocol.
- Use repeated fixed-preset, alternating-order controls rather than comparing
  unrelated historical samples.
- Keep diagnostic instrumentation and lean throughput comparisons separate.
- Record application submissions, host intervals/tails and valid GPU scopes.
- Report presented cadence, compositor latency or GPU utilization only if a
  supported measurement actually supplies them.
- A GPU timestamp span is not device utilization or end-to-end latency.
- Record rejected/interrupted runs and exclusion reasons before interpreting
  results.

### Thresholds are unresolved

VSVR previously used 5% gates for small experiments. A renderer fork has a higher
maintenance cost, so simply recycling that threshold may be inappropriate.

Suggested discussion starting point: require a repeatable **10% application
throughput improvement** at an agreed shadow-enabled preset, beyond observed
noise, with no meaningful pacing/visual regression. This is a proposal, not a
user-approved requirement or predicted result.

Decide whether headroom/latency improvement alone can justify continuation when
throughput is flat, and what evidence would establish it.

Also decide:

- Initial shadow preset: Very High exposes the target cost; Medium may represent
  typical use. Use one as the primary gate, then validate others.
- Required sample count/duration and warm-up policy.
- Tail-frame tolerance and visual rejection rules.
- Stop budget: maximum bounded increments before a decisive comparison.
- Whether gains must persist across both a dense shadow scene and a lighter scene.

## 11. Repository and upstream workflow

Recommended layout:

- Separate VulkanStory fork, keeping upstream lineage.
- A base branch close to upstream `rewrite`.
- A VR experiment branch with small, coherent changes.
- `upstream` remote for the original repository; fork remote for our changes.
- Track the integration commit and compatibility profile at every handoff.

Prefer upstream merges for shared/published experiment history. Rebase is useful
for private unpublished work but is not maintenance-free. Neither strategy
automatically resolves renderer/XR/profile conflicts; revalidate changed contracts.

Minimize divergence by separating:

1. Backend-neutral eye/frame contract changes.
2. Exact per-eye sizing.
3. Shared-shadow production/receiving.
4. Instrumentation and comparison.
5. Optional transfer-path optimization.

If upstream accepts these, contribution can reduce long-term fork maintenance.
No upstream acceptance is assumed. Do not bundle unrelated optimizations or
changes to its bootstrap conventions into VR commits.

This brief is authored in the VSVR repository for discussion. When the separate
experiment is created, make a reviewed copy the starting reference there; resolve
or import the relative evidence links below so they remain usable. Do not copy
game binaries, installed assets, private settings or local traces into a public
repository.

## 12. Deployment and human-test boundaries

- Reuse VulkanStory's supported package/bootstrap/profile approach.
- Use an isolated, explicitly authorized game installation/test target; do not
  casually replace the accepted VSVR installation.
- The experiment must not load the unchanged VSVR GL mod.
- Verify all required profile files, not only the five checked during research.
- Keep the accepted package and exact settings rollback independently verified.
- Use only the authorized disposable world. Do not inspect other saves.
- Headset checks require readiness confirmation and explicit test instructions.
- Save and exit normally; collect fresh logs and cleanup evidence.
- Do not change SteamVR/headset/runtime settings to rescue a benchmark without
  approval and recording the change.

The future fork needs a deployment/test workflow appropriate to its bootstrap.
VSVR's ordinary mod ZIP deployment script must not be reused unchanged for
adjacent proxy DLL installation.

## 13. Decisions for Grill with Docs

These are document prompts, not decisions already made:

1. **Success:** What benefit is large enough to justify a maintained fork?
   Throughput, latency, GPU headroom, feature coverage, or a combination?
2. **First slice:** Is exact eye sizing plus shared shadows the bounded starting
   increment, or do we first need a feature-equivalent baseline?
3. **Fork versus contribution:** What upstream cooperation is necessary, and
   what do we control ourselves if it is unavailable?
4. **Ownership:** Extend VulkanStory's internal XR owner or define an upstream
   public contract? Which current VSVR behaviors actually need porting?
5. **Shadows:** What is the conservative stereo coverage policy, and which
   callbacks/targets are the producer boundary?
6. **Parity:** Which effects must match before any speed claim? How do we handle
   entities/UI that differ between renderers?
7. **Quality:** What visual/temporal deviations are acceptable without calling
   the experiment a quality downgrade?
8. **Measurement:** Which preset, scenes, sample counts and metrics establish a
   meaningful result without repeating expensive telemetry dead ends?
9. **Budget:** When do we stop? What unresolved gate prohibits the next increment?
10. **Compatibility:** Which game profile, GPU/runtime and render-mod set are
    initially supported?
11. **Distribution:** Local experiment only, private shared fork or public
    contribution? Which permission/dependency questions gate each?
12. **Maintenance:** How much upstream divergence and profile upkeep are acceptable?

## 14. What the resulting spec should contain

- Settled goal, scope and non-goals.
- Explicit assumptions and permission/deployment boundaries.
- Source-mapped eye/frame/resource/shadow contracts.
- Feature parity matrix and benchmark protocol.
- Numerical continuation and stop criteria.
- Agreed test seams and headset acceptance responsibilities.
- Dependency-ordered, independently reviewable tickets with bounded outcomes.
- Reproducible packages, logs, upstream pins and rollback procedure.

Do not create tickets merely by turning every research idea into a work item.
Each ticket should close an actual gate or test one measurable hypothesis.

## 15. Evidence pack

- [VulkanStory integration assessment](vulkanstory-integration-assessment.md):
  pinned source findings, scanner/XR conflicts, ownership and permission limits.
- [Vulkan/DirectX cost-benefit](vulkan-directx-migration-cost-benefit.md):
  migration options, interop costs and desktop-setting dependencies.
- [Opportunity reconciliation](mod-performance-ceiling-and-architecture.md):
  prior experiments, implemented work and closed candidates.
- [Renderer-wide before/after inventory](renderer-wide-cleanup-and-consolidation.md):
  existing VSVR optimizations to retain or compare semantically.
- [Shadow GPU research](shadow-gpu-render-time-research.md):
  measured scopes and quality-preserving shadow constraints.
- [VSVR deployment/testing workflow](../diagnostic-poc-install.md):
  baseline safety and measurement conventions, not a Vulkan bootstrap installer.
- [Pinned VulkanStory upstream](https://github.com/KillerPixelCrew/VulkanStory/tree/f6bb8db756c92c2cb0a96650ce0afbd7de157a61):
  source starting point; recheck before implementation.

No Vulkan migration gain has been measured. This brief makes the experiment
decidable; it does not presume its conclusion.
