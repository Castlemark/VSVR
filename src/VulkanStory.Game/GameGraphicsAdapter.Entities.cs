using VulkanStory.Render.Vulkan;
using System.Diagnostics;
using VulkanStory.Render.Vulkan.Vr;
// Retained entity/hand native draw implementation; baseline 386e0d05386d0b228b439d09aeca851428f7bbf3.
using System;
using System.Collections.Generic;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

// Vulkan-native render systems (docs/vulkan.md), Phase 3b decision 5
// stage 2: the entity system on the native device API.
//
// What it draws: every entity's animated shape - the body through entityanimated in the Opaque
// stage (SystemRenderEntities.OnRenderOpaque3D's batched loop) and the same body through
// shadowmapentityanimated in the two shadow stages (SystemRenderEntities.OnRenderFrameShadows).
// Both reach here one sub-mesh at a time through ClientPlatformAbstract.RenderEntityMesh, the
// seam RenderAPIBase.RenderMultiTextureMesh draws through.
// Where the other side is: the seam's neutral body, which is the RenderMesh(MeshRef) call it
// replaced and which the OpenGL path still runs (ClientPlatformWindows.RenderMesh ->
// GL.DrawElements). NativeEntitiesEnabled false takes that route on the Vulkan device too,
// which is what the differential tests compare against.
// Target and slots: whatever the stage bound. Opaque -> Primary, with every bound colour slot
// in scope; shadow -> FrameBuffers[11]/[12], which have no colour attachment at all.
// State that is not obvious:
//   - the motion attachment is a colour WRITE MASK here, never a draw-buffer toggle (decision 4).
//     FrameState.MotionWriteActive is the platform's own window state, so the pipeline masks the
//     motion slot off when the window is shut and gives it replace-blend (ONE, ZERO, FUNC_ADD)
//     when it is open - exactly what ClientPlatformWindows.ApplyOptimumMotionBlendState does.
//     A slot past the motion attachment is masked off as well, so nothing Vulkan leaves
//     undefined reaches an attachment GL would have kept (rule 9).
//   - the SSAO G-buffer slots (2 and 3, present only when Primary carries them) take replace-blend
//     too, which is the branch GlToggleBlend takes under RenderSSAO;
//   - colour 0 and the glow slot 1 take the standard alpha blend GlToggleBlend(true) sets, because
//     the caller turned blending on before the loop;
//   - cull off, depth test on, depth write on, compare LESS: what SystemRenderEntities sets
//     immediately before both loops (GlDisableCullFace / GlEnableDepthTest / GlToggleBlend(true))
//     and what ChunkRenderer left for the shadow stage, stated outright rather than read back
//     out of the tracker (decision 3);
//   - the draw is recorded INSIDE the stage's own declared pass, not a pass of its own: it names
//     BoundPassName() with every slot, so RenderTargetManager.DeclarePass coalesces and
//     EndNativePass(keepScope: true) leaves the scope open. One entity per rendering scope would
//     otherwise cost an end/begin pair per entity per frame.
//   - the bone matrices are NOT re-uploaded here. EntityShapeRenderer keeps calling
//     UBO.Update("Animation", ...), which lands in the device's animation storage ring with its
//     per-(frame, version) snapshot dedup; the native draw passes the real mesh id into
//     BindProgramSets, which is what makes the ring's snapshot resolve for this draw.
// What it deliberately does NOT take native, and why:
//   - held items through the `standard` program (EntityShapeRenderer.RenderItem). Their cull mode
//     is decided per draw by renderInfo.CullFaces inside the VSEssentials fork, through
//     GlDisableCullFace/GlEnableCullFace, and no seam carries it; a native pipeline would have to
//     read it back off the tracker, which decision 3 forbids. It needs a seam in the fork, which
//     is that fork's own change.
//   - the `instanced` program: ShaderPrograms.Instanced has no vanilla call site in this tree
//     (registration and manifest only), so there is nothing to port. The entity renderers'
//     instanced draws go through RenderMeshInstanced with mod-registered shaders.
// What pins it: NativeEntityDrawTests (old route against native route, colour and the motion
// attachment) and Optimum.Tests/native-world-systems-coverage-tests.cs (the lib seam).
internal sealed partial class GameGraphicsAdapter
{
    /// <summary>
    /// False routes entity draws through <see cref="RenderMesh(MeshRef)" /> on the Vulkan device
    /// instead of selecting the dedicated native entity pass.
    /// </summary>
    // On by default; VULKANSTORY_VK_NATIVE_ENTITIES=0 sends every entity draw to the neutral body.
    internal bool NativeEntitiesEnabled { get; set; } = Environment.GetEnvironmentVariable("VULKANSTORY_VK_NATIVE_ENTITIES") != "0";

    /// <summary>The programs this file owns. Anything else takes the seam's neutral body.</summary>
    private const string EntityAnimatedPass = "entityanimated";

    private const string EntityShadowPass = "shadowmapentityanimated";

    /// <summary>
    /// The texture the client declared for a sampler, or 0 - which resolves to the placeholder.
    /// The table is <see cref="programTextures" />, filled by <see cref="BindProgramTexture" />
    /// when the client binds a texture to an original program sampler.
    /// A program whose draws are all native never runs the emulated resolve that fills the push
    /// block's slots from the texture units, so the native draw has to resolve every sampler the
    /// program declares, not only the one the seam names.
    /// </summary>
    internal int DeclaredProgramTexture(int programId, string samplerName) =>
        programTextures.GetValueOrDefault((programId, samplerName));

    /// <summary>
    /// Fast path for consecutive entity draws with the same program, target and mesh layout.
    /// </summary>
    private readonly record struct NativeEntityKey(
        int ProgramId, int FramebufferId, int LayoutId, int ColorCount, int MotionIndex, bool MotionOpen);

    private NativeEntityKey nativeEntityKey;
    private NativePipeline? nativeEntityPipeline;
    private readonly NativePipelineDescription nativeEntityPipelineRequest = new() { DepthTest = true, DepthWrite = true };
    private readonly Dictionary<(int ColorCount, int MotionIndex, bool MotionOpen), AttachmentBlend[]> nativeEntityBlends = new();
    private NativeTexture[] nativeEntityTextures = Array.Empty<NativeTexture>();
    private int[] nativeEntityReads = Array.Empty<int>();
    private bool nativeEntityReported;

    /// <summary>
    /// The entity pass description for the last target drawn into. The device keeps it only
    /// between BeginNativePass and EndNativePass, which clears its reference even with keepScope,
    /// so one description serves every draw on that target; only its reads change per draw.
    /// </summary>
    private NativePassDescription? nativeEntityPass;

    /// <summary>An entity's shape: the native draw inside the stage's pass, or the neutral body.</summary>
    /// <param name="mesh">Owned entity mesh.</param>
    /// <param name="samplerName">Original program sampler receiving the supplied texture.</param>
    /// <param name="textureId">Adapter-owned texture identifier.</param>
    internal void RenderEntityMesh(MeshRef mesh, string samplerName, int textureId)
    {
        if (!NativeEntitiesEnabled || device == null || mesh == null)
        {
            if (opaqueSession != null) EntityReplay("native entities disabled or missing mesh");
            RenderMesh(mesh!);
            return;
        }
        VulkanDevice renderer = RequireDevice();
        renderer.GpuMark("entities");

        ShaderProgramBase? program = ShaderProgramBase.CurrentShaderProgram;
        FrameBufferRef? target = currentFramebuffer;
        var vao = mesh as VAO;
        if (program == null || target == null || vao == null || vao.VaoId == 0 || vao.Disposed ||
            !IsNativeEntityProgram(program))
        {
            if (opaqueSession != null && HasRigidEntityMotionScope) EntityReplay("non-stock program, sampler or mesh");
            RenderMesh(mesh);
            return;
        }

        int layoutId = renderer.NativeMeshLayoutId(vao.VaoId);
        if (layoutId < 0)
        {
            if (opaqueSession != null) EntityReplay("unsupported mesh layout");
            RenderMesh(mesh);
            return;
        }

        NativePipeline? pipeline = NativeEntityPipelineFor(program, target, layoutId);
        if (pipeline == null)
        {
            if (opaqueSession != null) EntityReplay("native pipeline unavailable");
            RenderMesh(mesh);
            return;
        }

        if (opaqueSession is { } session && program.PassName == EntityAnimatedPass &&
            TrySharedEntity(session, renderer, program, target, vao, pipeline, samplerName, textureId)) return;

        // Every sampler the program declares, resolved from what the client declared for it, with
        // this draw's own texture for the sampler the seam names.
        ResolveNativeEntityTextures(pipeline, program.ProgramId, samplerName, textureId);

        NativePassDescription pass = NativeEntityPassFor(target.FboId);
        pass.Reads = nativeEntityReads;
        if (renderer.TryRightPrefix(pass, pipeline, vao.VaoId, nativeEntityTextures, nativeEntityReads)) return;

        bool drawn = false;
        bool passOpened = false;
        try
        {
            if (passOpened = renderer.BeginNativePass(pass))
            {
                drawn = renderer.DrawNativeMesh(pipeline, vao.VaoId, nativeEntityTextures);
            }
        }
        finally { renderer.EndNativePass(keepScope: true); }
        if (drawn) RuntimeStats.drawCallsCount++;
        else RejectSceneDraw(passOpened ? "entity native mesh draw rejected" : "entity native pass declined");
    }

    private readonly record struct PendingEntity(object Entity, VAO Mesh, long Revision, int Program,
        int Texture, bool Motion, VulkanDevice.EntityView View);
    private readonly Queue<PendingEntity> pendingEntities = new();
    private readonly HashSet<object> scheduledBodies = new(ReferenceEqualityComparer.Instance);

    internal void BeginStockBodies(GameRenderSession session)
    {
        if (primaryStage != PrimaryStage.Terrain || !session.CanPairEntityDepth) return;
        long start = XrRuntime.ProfileTimedRun ? Stopwatch.GetTimestamp() : 0;
        session.ScheduleStockBodies(scheduledBodies);
        if (XrRuntime.ProfileTimedRun) PairWork.ScheduleTicks += Stopwatch.GetTimestamp() - start;
        RequireDevice().ReserveEntityPrefix = xrWorkspaceCount == 1 && scheduledBodies.Count != 0;
        if (XrRuntime.ProfileTimedRun && scheduledBodies.Count == 0) PairWork.EmptySchedules++;
    }
    private readonly NativePassDescription stereoEntityPass = new()
    {
        Name = "Entities/MultiviewBody", ColorSlots = uint.MaxValue, Flags = PassFlags.AllowSplit
    };

    private readonly List<VulkanDevice.EntityView> entityViews = new();
    private readonly HashSet<string> entityReports = new();
    private int reportedSharedEntities;

    private bool EntityReplay(string reason)
    {
        if (XrRuntime.ProfileTimedRun) PairWork.EntityReplays++;
        if (entityReports.Add(reason)) platform!.Logger.Notification("VulkanStory: OpenXR entity replay: {0}", reason);
        return false;
    }

    private bool TrySharedEntity(GameRenderSession session, VulkanDevice renderer, ShaderProgramBase program,
        FrameBufferRef target, VAO mesh, NativePipeline stock, string sampler, int texture)
    {
        long revision = MeshGeometryRevision(mesh);
        if (rigidEntityScope.Identity is not { } entity || revision < 0 ||
            !ReferenceEquals(program, ShaderPrograms.Entityanimated) || sampler != "entityTex" ||
            !ReferenceEquals(target, platform!.FrameBuffers[0]))
            return EntityReplay("outside stock opaque body dispatch");

        bool motion = FrameState.MotionWriteActive;
        if (XrRuntime.ProfileTimedRun)
        {
            if (renderer.TerrainEyeIndex == 1) PairWork.RightBodies++;
            else PairWork.LeftBodies++;
        }
        if (!scheduledBodies.Contains(entity))
        {
            if (XrRuntime.ProfileTimedRun) PairWork.LocalBodies++;
            return EntityReplay("eye-local or outside paired stock schedule");
        }
        if (renderer.TerrainEyeIndex == 1)
        {
            if (!BeginRightBody(renderer))
            {
                if (XrRuntime.ProfileTimedRun) PairWork.OrderedBodies++;
                return EntityReplay("earlier right scene work requires ordered draw");
            }
            // Skipped left bodies stay left-only. Never enable a command earlier
            // than one already consumed, even when the right traversal reorders.
            while (pendingEntities.TryPeek(out var next) &&
                (!ReferenceEquals(next.Entity, entity) || !ReferenceEquals(next.Mesh, mesh)))
                pendingEntities.Dequeue();
            if (!pendingEntities.TryDequeue(out var entry))
            {
                if (XrRuntime.ProfileTimedRun) PairWork.MissingBodies++;
                return EntityReplay("right-only or no compatible left draw");
            }
            ResolveNativeEntityTextures(stock, program.ProgramId, sampler, texture);
            string? refusal = entry.Revision != revision || entry.Program != program.ProgramId || entry.Texture != texture ||
                entry.Motion != motion ? "changed geometry or material" :
                renderer.IncludeRightEntity(entry.View, program.ProgramId, target.FboId, motion, nativeEntityTextures);
            if (refusal != null)
            {
                if (XrRuntime.ProfileTimedRun) PairWork.ChangedBodies++;
                return EntityReplay(refusal);
            }
            if (XrRuntime.ProfileTimedRun) PairWork.MatchedEntities++;
            if (entityReports.Add("shared"))
                platform.Logger.Notification("VulkanStory: OpenXR entityanimated multiview viewMask=3: direct primary draw consumed by both eyes");
            return true;
        }
        long start = XrRuntime.ProfileTimedRun ? Stopwatch.GetTimestamp() : 0;
        if (primaryStage != PrimaryStage.Terrain || !session.CanPairEntityDepth ||
            (xrWorkspaceCount == 2 && renderer.PrimaryPasses != primarySerial))
            return EntityReplay("unpaired terrain depth or camera");
        if (pendingEntities.Count == entityViews.Count) entityViews.Add(new());
        var view = entityViews[pendingEntities.Count];
        string? reason = renderer.PrepareEntityView(view, stock, target.FboId, mesh.VaoId, motion,
            session.RightWorld, out var stereo);
        if (XrRuntime.ProfileTimedRun) PairWork.EntityTicks += Stopwatch.GetTimestamp() - start;
        if (reason != null) return EntityReplay(reason);
        ResolveNativeEntityTextures(stock, program.ProgramId, sampler, texture);
        var pass = stereoEntityPass;
        pass.FramebufferId = renderer.StereoPrimaryTarget;
        Span<int> reads = stackalloc int[nativeEntityReads.Length + 1];
        nativeEntityReads.CopyTo(reads);
        reads[^1] = renderer.StereoLiquidDepth;
        try
        {
            using var timing = XrRuntime.ProfileTimedRun ? renderer.BeginGpuSection("xr_mv_entity") : default;
            if (!renderer.BeginNativePass(pass, reads) ||
                !renderer.DrawStereoEntity(view, stereo!, mesh.VaoId, nativeEntityTextures))
                throw new InvalidOperationException("Multiview entity: " + renderer.NativeDrawRefusal);
        }
        finally
        {
            renderer.EndNativePass(keepScope: true);
        }
        RuntimeStats.drawCallsCount++;
        if (XrRuntime.ProfileTimedRun) PairWork.EntityDraws++;
        renderer.PublishSplitPrimary(0);
        pendingEntities.Enqueue(new(entity, mesh, revision, program.ProgramId, texture, motion, view));
        if (pendingEntities.Count > reportedSharedEntities)
        {
            reportedSharedEntities = pendingEntities.Count;
            platform.Logger.Notification("VulkanStory: OpenXR entity Multiview: {0} direct primary candidates this pair", reportedSharedEntities);
        }
        return true;
    }

    /// <summary>
    /// The stage's own pass on <paramref name="framebufferId" />, so the declaration coalesces and
    /// the scope stays open across the whole loop; the draw closes it with keepScope for the same
    /// reason. Rebuilt only when the stage moves to another target.
    /// </summary>
    private NativePassDescription NativeEntityPassFor(int framebufferId)
    {
        if (nativeEntityPass != null && nativeEntityPass.FramebufferId == framebufferId) return nativeEntityPass;
        nativeEntityPass = new NativePassDescription
        {
            Name = "Entities/" + framebufferId,
            FramebufferId = framebufferId,
            ColorSlots = uint.MaxValue,
            Flags = PassFlags.AllowSplit,
        };
        return nativeEntityPass;
    }

    /// <summary>Whether the program in use is one this file draws natively.</summary>
    private static bool IsNativeEntityProgram(ShaderProgramBase program)
    {
        if (!string.Equals(program.PassName, EntityAnimatedPass, StringComparison.Ordinal) &&
            !string.Equals(program.PassName, EntityShadowPass, StringComparison.Ordinal))
        {
            return false;
        }

        // A sampler the client gave its own filtering or wrap mode to is bound through the unit's
        // sampler override, which a native draw does not read. Neither vanilla entity program does
        // that; if one ever did, the neutral body keeps it correct instead of silently losing it.
        if (program.customSamplers.Count != 0 || program.clampTToEdge) return false;

        // The vanilla programs, and the program the shader registry holds under the same pass
        // name: VSEssentials' first-person hands (ModSystemFpHands.fpModeHandShader) registers its
        // own entityanimated (ALLOWDEPTHOFFSET, its own Animation and, under TAA, AnimationPrev
        // blocks), which replaces the registry entry. On 2026-09-16 that program drew the arm
        // several times too large through this route with TAA on, with every bound input traced
        // equal; on 2026-09-17 the same repro (VULKANSTORY_VK_NATIVE_ENTITIES=all,
        // VULKANSTORY_VK_NATIVE_SHADERS=force, TAA on, headless) no longer showed it - the parity dump
        // of the hand region matched the neutral body (depth identical, motion within 0.0023) -
        // after the native routes that ran around it had changed. The cause was never named.
        // Anything else registered under these names stays on the neutral body (decision 1);
        // VULKANSTORY_VK_NATIVE_ENTITIES=all admits every program with the pass name.
        if (!AllEntityPrograms &&
            !ReferenceEquals(program, ShaderPrograms.Entityanimated) &&
            !ReferenceEquals(program, ShaderPrograms.Shadowmapentityanimated) &&
            !IsRegistryProgram(program))
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// Whether the shader registry holds this program under its pass name. Only a program the
    /// registry registered (PassId set, from 1) is looked up: ShaderRegistry's type initializer
    /// publishes uncompiled programs into ShaderPrograms.*, so a program the registry never saw
    /// must not be the first thing to touch it - that is what crashed the OpenGL loading screen
    /// when the upscaler stand-down called into it during startup.
    /// </summary>
    internal static bool IsRegistryProgram(ShaderProgramBase program) =>
        program.PassId > 0 && program.PassName != null &&
        ReferenceEquals(program, ShaderRegistry.getProgramByName(program.PassName));

    private static readonly bool AllEntityPrograms =
        Environment.GetEnvironmentVariable("VULKANSTORY_VK_NATIVE_ENTITIES") == "all";

    /// <summary>
    /// The pipeline for this program, target, mesh shape and motion-window state, rebuilt only
    /// when one of those changes. Every piece of fixed state is stated from client state: the
    /// stage's own toggles, the platform's motion window, and the target's attachment count.
    /// </summary>
    private NativePipeline? NativeEntityPipelineFor(ShaderProgramBase program, FrameBufferRef target, int layoutId)
    {
        int colorCount = target.ColorTextureIds?.Length ?? 0;
        int motionIndex = FrameState.MotionAttachment;
        if (motionIndex < 0 || motionIndex >= colorCount) motionIndex = -1;
        bool motionOpen = motionIndex >= 0 && FrameState.MotionWriteActive;

        var key = new NativeEntityKey(program.ProgramId, target.FboId, layoutId, colorCount, motionIndex, motionOpen);
        if (nativeEntityPipeline != null && key.Equals(nativeEntityKey) &&
            RequireDevice().IsNativePipelineLive(nativeEntityPipeline))
        {
            return nativeEntityPipeline;
        }

        RenderTargetFormats? formats = RequireDevice().NativeTargetFormats(target.FboId, uint.MaxValue);
        if (formats == null) return null;

        var description = nativeEntityPipelineRequest;
        description.ProgramId = program.ProgramId;
        description.PassName = program.PassName;
        description.VertexLayoutId = layoutId;
        description.Blend = NativeEntityBlend(formats.ColorFormats.Length, motionIndex, motionOpen);
        description.Targets = formats;

        NativePipeline? pipeline = RequireDevice().RequestNativePipeline(description, out string error, reuseDescription: true);
        if (pipeline == null)
        {
            if (!nativeEntityReported)
            {
                nativeEntityReported = true;
                platform!.Logger.Warning("VulkanStory: no native pipeline for '{0}': {1}", program.PassName, error);
            }
            nativeEntityPipeline = null;
            return null;
        }

        nativeEntityReported = false;
        nativeEntityKey = key;
        nativeEntityPipeline = pipeline;
        return pipeline;
    }

    /// <summary>
    /// The per-attachment blend the OpenGL body would be drawing with: standard alpha blending on
    /// the shaded slots, replace on the SSAO G-buffer slots, replace on the motion attachment
    /// while its window is open and no write at all when it is shut or the slot is past it.
    /// </summary>
    private AttachmentBlend[] NativeEntityBlend(int colorCount, int motionIndex, bool motionOpen)
    {
        var key = (colorCount, motionIndex, motionOpen);
        if (nativeEntityBlends.TryGetValue(key, out var blend)) return blend;
        blend = new AttachmentBlend[Math.Max(colorCount, 1)];
        // The attachments the shading pass writes: everything before the motion attachment, or
        // every bound slot when there is none. 2 without the SSAO G-buffer, 4 with it.
        int shaded = motionIndex >= 0 ? motionIndex : colorCount;
        for (int i = 0; i < blend.Length; i++)
        {
            AttachmentBlend attachment = AttachmentBlend.Default;
            if (i == motionIndex)
            {
                if (!motionOpen)
                {
                    attachment.WriteMask = 0;
                }
                else
                {
                    Replace(ref attachment);
                }
            }
            else if (i >= shaded)
            {
                // Past the motion attachment: nothing the entity programs declare an output for.
                attachment.WriteMask = 0;
            }
            else if (i >= 2)
            {
                // The SSAO G-buffer's normal and position slots: GlToggleBlend's RenderSSAO branch.
                Replace(ref attachment);
            }
            else
            {
                // Colour and glow: GlToggleBlend(true), EnumBlendMode.Standard.
                attachment.Enabled = true;
                attachment.SrcColor = BlendFactor.SrcAlpha;
                attachment.DstColor = BlendFactor.OneMinusSrcAlpha;
                attachment.ColorOp = BlendOp.Add;
                attachment.SrcAlpha = BlendFactor.SrcAlpha;
                attachment.DstAlpha = BlendFactor.OneMinusSrcAlpha;
                attachment.AlphaOp = BlendOp.Add;
            }
            blend[i] = attachment;
        }
        nativeEntityBlends.Add(key, blend);
        return blend;
    }

    /// <summary>(ONE, ZERO) with FUNC_ADD on every channel: the source wins, blending or not.</summary>
    private static void Replace(ref AttachmentBlend attachment)
    {
        attachment.Enabled = true;
        attachment.SrcColor = BlendFactor.One;
        attachment.DstColor = BlendFactor.Zero;
        attachment.ColorOp = BlendOp.Add;
        attachment.SrcAlpha = BlendFactor.One;
        attachment.DstAlpha = BlendFactor.Zero;
        attachment.AlphaOp = BlendOp.Add;
    }

    /// <summary>
    /// This draw's sampled textures: the seam's texture for the sampler it names, and what the
    /// client declared for every other sampler the program has. Reused buffers, because the
    /// batched loop calls this once per entity.
    /// </summary>
    private void ResolveNativeEntityTextures(NativePipeline pipeline, int programId, string samplerName, int textureId)
    {
        string[] names = pipeline.SamplerNames;
        if (nativeEntityTextures.Length != names.Length)
        {
            nativeEntityTextures = new NativeTexture[names.Length];
            nativeEntityReads = new int[names.Length];
        }
        for (int i = 0; i < names.Length; i++)
        {
            int id = string.Equals(names[i], samplerName, StringComparison.Ordinal)
                ? textureId
                : DeclaredProgramTexture(programId, names[i]);
            nativeEntityTextures[i] = new NativeTexture(pipeline.Sampler(names[i]), id);
            nativeEntityReads[i] = id;
        }
    }
}
