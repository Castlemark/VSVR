# Mod integration

## Choose a rendering interface

Mods using Vintage Story's ordinary `RenderAPI` reach the same graphics adapter
as the game. Game-facing texture/mesh IDs belong to a shared registry, so a mesh
uploaded through the API is not placed in a disconnected renderer.

Selected mod shader includes are preserved through asset resolution and the GLSL
rewriter. Owned passes resolve includes without initializing the game's shader
registry; ordinary registered stages keep the game's loading lifecycle. Changing
an include prevents use of the stock native shader
bundle; it does not by itself disable scene motion. Retained geometry stages must
still link with the required motion outputs before the renderer publishes them.

Reconstruction and frame-generation providers share a separate motion guide.
Depth-matching object vectors are retained; pixels without a matching writer use
depth/camera reprojection, with rotation-only reprojection for the sky. This gives
static custom geometry camera motion without replacing its shading. Independently
moving custom geometry still needs object/animation history: camera reprojection
does not supply that history or certify an absent object writer.

Programs using the ordinary game pose/model producer can use animated history
independently of their pass name. Eligibility requires linked motion output and
compatible `Animation`/`AnimationPrev` column-major `mat4` arrays, plus the existing
previous-camera/model uniforms. Pose uploads must cover whole matrices at offset
zero and fit the declared capacity. Capture follows accepted model writes and a
successful upload to the active program's pose buffer. Drawing checks both bound
pose buffers, the current frame/view, and unchanged model/warp inputs. Shader
reload, relink, world changes and later buffer writes invalidate readiness.

Pose histories retain original array identity and separate programs/views. Reusing
one pose for different transforms within a frame declines its writer; mesh or draw
order is not substituted for object identity. This ABI check does not reconstruct
arbitrary procedural deformation or prove a shader's motion equations. Such draws
still require their real previous inputs through the motion-writer contract below.

Rigid entity dispatch supplies the actual entity identity; drawing additionally
requires a model upload inside that callback and a linked rigid motion interface.
The core ground-storage producer supplies its actual inventory slot at each draw,
so distinct slots can share cached geometry without sharing transform history.
Replacing a stack resets that slot's history. Exact mesh members and geometry
revisions, shader/view changes, and world transitions invalidate stale captures.
An ordinary renderer callback can manage many objects, so its receiver alone does
not establish their identities. Unassociated custom subobjects and deformation
still need their real previous inputs through the explicit writer contract.

Direct OpenGL calls pass through a managed compatibility bridge when their exact
OpenTK entry points are supported. Both `OpenTK.Graphics.OpenGL.GL` and
`OpenTK.Graphics.OpenGL4.GL` feed the same context, resource and fixed-function
state implementation. Supported depth, culling, color-mask, viewport, blending
and scissor changes therefore affect subsequent Vulkan draws. Float scalar/vector,
array and matrix uniform writes use the game adapter's motion-input handling;
GL queries can borrow a game-created program without taking ownership of it.
Program-owned public locations are nonnegative and shared by both APIs, including
array element ranges; renderer storage offsets stay internal. Active-uniform
metadata and value reads use the linked program's retained interface/shadows.

Blend enable and color masks retain per-output indexed state. Clears apply those
masks, draw routing, clear depth and scissor rectangles; partial clears use owned
GPU programs without contributing samples to application occlusion queries.
Full image clears also work between rendering frames. Partial/masked clears
outside a frame still need a graphics recording scope. Sampler binding, scalar
float queries, core renderer strings and scoped debug-group state share the same
context as the draw calls.

GPU timer queries use timestamp pools, queue timestamp precision and nanosecond
conversion. Availability reads do not wait; result reads submit/wait for their
recording owner. Reusing/deleting a query retires its old pool through the GPU
timeline. Occlusion results share the existing segmented sample-query owner.
`Finish` submits pending work and waits on the renderer/transfer timelines.
Polygon offset is dynamic raster state, with mode-specific enable flags and zero
bias on unrelated draws.

Framebuffer operations share the game's framebuffer names and adapter views.
Read and draw bindings remain independent, and draw-buffer selections route
fragment outputs to physical attachments. Attachment views and deferred clears
retain their mip level. The 2D readback path uses the renderer's staging/timeline
ownership and applies pack row length, alignment, skips, byte swapping and channel
conversion; byte uploads honor the corresponding unpack row layout. Temporary
mod passes and motion windows restore the complete draw-buffer routing state.

Framebuffer blits and framebuffer-to-texture copies preserve the selected image
mip/layer, read buffer, draw-buffer routing and original source/destination
mapping. Same-format translations use image copies; scaled/clipped render-frame
blits use an owned fullscreen program with explicit nearest/linear sampling.
Self copies snapshot only the sampled rectangle and filter halo. The internal
draw does not contribute samples to an application's occlusion query. Scaled
blits outside an active renderer frame still need a graphics recording scope.
`DrawArrays` feeds the shared raw-mesh path without changing the VAO's element
buffer binding.

Mutable 2D/3D image definitions and subimage uploads share the renderer's texture
namespace. Reallocation preserves sampler state and compatible mip contents,
invalidates attachment views and retires old storage against GPU users. Volume
storage has actual depth and mip extents, with independently retained volume/cube
texture-unit bindings. Source conversion handles normalized scalar, half/float,
RGBA/BGRA and packed byte data with the unpack row/slice layout. Undefined mip
levels remain distinguishable from allocated storage in queries/completeness.

This bridge implements a subset of GL, not a complete desktop OpenGL driver.
Supported generic memory wrappers use OpenTK's native procedure table. The bridge
checks the loaded binding's metadata identity, slot and native signature before
publishing a callback; arrays and references stay pinned by the original wrapper.
The scanner admits a generic wrapper only when it reaches an implemented entry.
Callbacks stay rooted for process lifetime and the original table entries are
restored when routing is removed. Unexpected callback failures set a GL error,
increment the status counter and are logged without crossing the unmanaged ABI.
Zero-sized/independently shaped mutable mip backing, nonzero base-mip sampling,
outside-frame scaled blits/partial clears and additional shader/state operations remain
incomplete.
Native GL imports and graphics proc-address loaders still need explicit support.
When Vulkan routing is active, `ModGlUsage` examines enabled client mod metadata
before executing the code. Unsupported graphics access is refused through the
game's mod error path and reported in runtime status. OpenAL audio procedure
lookups are not graphics access. Passing this scan does not guarantee that a
mod's higher-level behavior works.

While Vulkan owns the game API, legacy instance `Harmony.UnpatchAll()` calls
without an owner are scoped to that instance's ID. Explicit owner IDs keep their
normal behavior. World/mod disposal therefore preserves other owners' live hooks,
including the renderer's resource cleanup routes.

The game's scoped managed-library loader derives dependency filenames from the
assembly's simple name. Full identities containing version, culture and key data
retain the original search order and CLR binding behavior. This repairs discovery
of present dependencies; it cannot supply an absent library or adapt its rendering.

```mermaid
flowchart TD
    Mod[Client mod] --> Scan[Graphics usage scan]
    Scan --> API[Game RenderAPI]
    Scan --> Declared[VulkanStory declared pass API]
    Scan --> GL[Direct GL access]
    API --> Adapter[Shared game graphics adapter]
    Declared --> Contract[Validate stage and attachments]
    Contract --> Graph[Vulkan frame graph]
    Adapter --> Graph
    GL --> Supported{Supported entry point?}
    Supported -->|Yes| Adapter
    Supported -->|No| Refused[Refused while Vulkan is active]
```

## Declared passes

The extension API lives in `VulkanStory.Game.ModRendering`. It lets a mod declare
which existing attachments its rendering reads and writes at a game render stage.
The adapter can then transition sampled images, open a compatible rendering scope
and restore state after the callback. It is not a shader-pack loader or a general
OpenGL translation layer.

Compile against the matching `VulkanStory.Game.dll` and official game API. Do not
bundle a second copy of the game integration assembly in your mod. It is supplied
by the VulkanStory early runtime. A hard assembly reference makes your mod depend
on that runtime being present; optional compatibility requires your own optional
integration/loading arrangement rather than assuming the namespace exists in
vanilla Vintage Story.

`VulkanStoryPassDecl` contains:

| Member | Meaning |
| --- | --- |
| `Name` | Unique pass name within the owning mod; re-registration replaces that name |
| `Slot` | Stage after whose ordinary registered renderers the callback runs |
| `Reads` | Existing named attachments sampled by the callback |
| `Writes` | Attachments written by the callback, on one target |
| `Draw` | Render-thread callback |
| `MotionWriter` | Optional motion declaration around the callback |
| `Prepare` | Stereo-only update once per pair at this slot; required for `SharedEffects` |
| `StereoScope` | Whether this pass can be isolated during stereo rendering |
| `Eye` | Read-only in `Draw`: left 0, right 1, otherwise -1 |
| `StereoMesh` | Optional opaque geometry provider replacing both stereo callbacks |

Registration validates and copies the declaration, including attachment arrays.
Editing your original object later does not update a registered pass. Register it
again when the intended declaration changes.

### Stereo world passes

The host snapshots all slots before the first eye. Registration changes take
effect next pair; keep resources alive through both eyes. `Unspecified` (the
default), `Ordered` and `SharedEffects` select full stereo replay before drawing.
Use `EyeLocal` only if drawing depends on the current eye and its ordered
attachments, not on interactions with the other eye or shared renderer state.
This runs `Draw` in place once per eye without disabling adjacent Multiview draws.
For **all** scopes, keep stereo `Draw` render-only. Put shared effects in
`Prepare`; `SharedEffects` without it is rejected at registration. The host runs
it before the first eye's draw or mesh provider, never during right-eye replay.
Desktop keeps the original `Draw` only (perform desktop updates when `Eye == -1`).
Legacy `Unspecified` callbacks still draw once per eye to preserve both images;
the host cannot deduplicate effects hidden inside those callbacks.

For an eye-local `Opaque` or `AfterOIT` pass writing exactly `PrimaryColor` and
`PrimaryDepth`, with no reads or motion writer, `StereoMesh` can return a
`VulkanStoryOpaqueMesh` instead. Supply one uploaded XYZ triangle mesh (float
position at location 0), an offset relative to `EntityPlayer.CameraPos` and a
linear RGB color. Supply geometry visible to either eye without left-eye culling.
The host draws it double-sided with replacement color, depth test and depth
write, using each eye's jittered view-projection. Adjacent compatible meshes
share one depth-tested batch per slot. After an intervening draw callback,
later meshes replay in order so they cannot occlude earlier contributions
across the callback. Keep the provider pure and implement the
equivalent `Draw` for desktop and replay. The log identifies the pass and
reason for isolated or full replay. A failed stereo callback or unmatched eye
withholds the pair.

## Stages

| Stage | Contract |
| --- | --- |
| `Before`, `Opaque`, `OIT`, `AfterOIT` | Scene-stage slots; target rules still apply |
| `AfterPostProcessing`, `AfterFinalComposition` | Post-processing/composition stage slots; declaration must match its target |
| `AfterBlit`, `Ortho`, `Done` | Default window-color target slots |
| `ShadowFar`, `ShadowFarDone`, `ShadowNear`, `ShadowNearDone` | Enum entries exist, but declared writes at these stages are refused |

Values align with the game's `EnumRenderStage`. Declared passes run after the
ordinary renderers of their slot. Shadow maps can be sampled through read handles;
they are not writable mod targets.

## Attachments

| Handle | Use |
| --- | --- |
| `PrimaryColor`, `PrimaryGlow` | Lit scene and glow color slots |
| `PrimaryGBufferNormal`, `PrimaryGBufferPosition` | AO G-buffer slots, when allocated |
| `PrimaryDepth` | Scene depth shared by Primary and Transparent |
| `PrimaryMotion` | Temporal motion; sample through the handle, write through a motion declaration |
| `TransparentAccumulation`, `TransparentRevealage`, `TransparentGlow` | OIT color slots |
| `LiquidDepth` | Read-only liquid depth prepass |
| `ShadowFarDepth`, `ShadowNearDepth` | Read-only shadow maps |
| `GodRays`, `BloomLowRes`, `Luma`, `SsaoBlurred` | Read-only effect targets |
| `DefaultColor` | Write-only window color |

Attachment existence depends on current framebuffers and enabled effects. Missing
reads drop out of the resolved read set; a pass that requires a missing write is
skipped. This means your callback must not assume optional targets exist merely
because registration succeeded.

Contract validation refuses:

- Missing name or draw callback, unknown stage or attachment.
- `SharedEffects` without `Prepare`.
- A pass that writes nothing and declares no motion writer.
- Reads and writes of the same named attachment in one declaration.
- Writes spanning multiple color targets.
- Direct writes to `PrimaryMotion` or to read-only effect/shadow handles.
- Reads from `DefaultColor`.
- Default target writes outside `AfterBlit`, `Ortho` or `Done`.
- Scene target writes in those default-target stages.
- Primary depth attached to the default target.

## Registration example

This example shows registration and lifetime handling. `DrawOverlay` is where
your mod performs its actual rendering through the game API; the declaration
does not supply a shader or geometry for you.

```csharp
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using VulkanStory.Game.ModRendering;

public sealed class ExampleOverlay : ModSystem
{
    private ICoreClientAPI? client;

    public override void StartClientSide(ICoreClientAPI api)
    {
        client = api;
        var pass = new VulkanStoryPassDecl
        {
            Name = "example-overlay",
            Slot = EnumVulkanStoryPass.Ortho,
            Writes = new[] { EnumVulkanStoryAttachment.DefaultColor },
            Draw = DrawOverlay
        };
        if (!api.RegisterVulkanStoryPass(this, pass, out string reason))
            api.Logger.Warning("Overlay registration refused: {0}", reason);
    }

    private void DrawOverlay(VulkanStoryPassDecl pass)
    {
        // Draw your own uploaded geometry through client.Render here.
    }

    public override void Dispose()
    {
        client?.UnregisterVulkanStoryPasses(this);
        client = null;
    }
}
```

Register and mutate the registry on the main/render thread. Ownership uses the
ModSystem's mod ID, with the assembly name as a fallback. The registry also removes
registrations on world leave. Dispose your own textures/meshes and event handlers;
registry removal does not own every resource your mod created.

## Motion writers

A moving object's shader needs its previous unjittered position; camera-only
reprojection cannot describe the object's own movement. Motion writers open a
controlled motion attachment window on Primary in `Opaque` or `AfterOIT`.

| Mode | Behavior |
| --- | --- |
| `WithColor` | Shade normal Primary color slots and write motion |
| `MotionOnly` | Write velocity for geometry already shaded |

Attach a `VulkanStoryMotionWriterDecl` to a pass, or register a standalone writer
with `RegisterVulkanStoryMotionWriter` and call `BeginMotionWriter` around your
draw. The standalone begin requires the exact registered writer instance. Only
call `EndMotionWriter` after begin returned true, and put it in `finally`.

The shader contract is:

```glsl
#if TAAMOTION > 0
layout(location = TAAMOTIONLOCATION) out vec4 motionOutput;
// In the draw's shader:
// motionOutput = vec4(previousPixel - currentPixel, reactive, writerDepth);
#endif
```

R/G are render-pixel movement from unjittered projections, B is reactive amount
in 0–1, and A matches the written window depth including offsets. If no previous
position exists, the shader still supplies reactivity and writes zero motion and
writer depth. Do not include raster jitter in object motion.

Motion windows use replacement blending. Begin can decline outside the temporal
window, on a wrong target/stage, for an unregistered writer, or when routing is
inactive. A pixel without a valid object writer uses camera reprojection. On
OpenGL, registration has no rendering effect and motion begin returns false.

## Failure handling and compatibility work

Contract errors are returned at registration. Callback exceptions are logged;
the adapter restores pass state before continuing its declared-pass processing.
That does not turn an invalid resource lifetime into a supported draw path.
Retain GPU-facing resources through their use and use the API's resource owners.

When adapting a direct-GL mod, identify the actual operations it requires: mesh
uploads, texture formats, shader changes, target access, readbacks and stage timing.
Move those operations to game RenderAPI or a declared pass, then verify temporal
motion and optional targets. A generic compatibility flag cannot establish this.

Authoritative declarations and validation are in
[VulkanStoryModPasses.cs](../src/VulkanStory.Game/ModRendering/VulkanStoryModPasses.cs).
Game-side execution is in
[GameGraphicsAdapter.ModPasses.cs](../src/VulkanStory.Game/GameGraphicsAdapter.ModPasses.cs).
