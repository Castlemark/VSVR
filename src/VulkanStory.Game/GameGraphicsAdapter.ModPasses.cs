using System.Globalization;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.ModRendering;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    // Host migrated from VulkanClientPlatform.ModPasses.cs at
    // 386e0d05386d0b228b439d09aeca851428f7bbf3. State belongs to this sidecar.
    private const PassFlags ModPassFlags = PassFlags.OpenSampling | PassFlags.AllowSplit;
    private readonly Dictionary<(VulkanStoryPassDecl Pass, List<FrameBufferRef> Buffers, int Motion), ModPassPlan> modPassPlans = new();
    private readonly HashSet<VulkanStoryPassDecl> modPassFailuresLogged = new(ReferenceEqualityComparer.Instance);
    private long modPassRegistryVersion = -1;
    private EnumRenderStage? modRenderStage;
    private readonly Dictionary<EnumRenderStage, (string Begin, string After)> stageGpuLabels = new();
    private PassDeclaration? stageStatedDeclaration;
    private EnumRenderStage? stageStatedSlot;
    private bool modMotionWriterActive;
    private int modMotionFramebuffer;
    private uint modMotionDrawBuffers;
    private int[]? modMotionDrawRoutes;
    internal long ModPassesRun { get; private set; }
    internal long ModPassesSkipped { get; private set; }
    internal string? CurrentModPass { get; private set; }
    private VulkanStoryPassRegistration[][] stereoMods = [];
    private long stereoModsVersion = -1;
    private bool stereoModsActive, stereoModsFailed;
    private bool stereoNeedsLuma;
    private string? modReplayReason, reportedReplay;
    internal bool ModsRequireFullReplay => stereoModsActive && modReplayReason != null;
    private readonly Dictionary<VulkanStoryPassDecl, int> pendingMods = new();
    private readonly HashSet<VulkanStoryPassDecl> completedMods = new();
    private readonly HashSet<(string Mod, string Name, string Scope, string Cause)> modReports = new();

    private void ReportMod(VulkanStoryPassRegistration pass, string scope, string cause)
    {
        if (modReports.Add((pass.ModId, pass.Decl.Name, scope, cause)))
            platform!.Logger.Notification("VulkanStory: OpenXR mod {0}/{1} ({2}) {3}: {4}",
                pass.ModId, pass.Decl.Name, pass.Decl.Slot, scope, cause);
    }

    private string? BeginStereoMods(string? replay)
    {
        var snapshot = VulkanStoryModPasses.StereoSnapshot(ref stereoModsVersion, stereoMods);
        if (!ReferenceEquals(snapshot, stereoMods))
        {
            stereoMods = snapshot;
            PrepareStereoMods();
        }
        stereoModsActive = true;
        stereoModsFailed = false;
        replay ??= modReplayReason;
        if (replay != null && reportedReplay != replay)
        {
            reportedReplay = replay;
            foreach (var slot in stereoMods)
            foreach (var pass in slot)
                if (pass.Decl.StereoScope == VulkanStoryStereoScope.EyeLocal)
                    ReportMod(pass, "full stereo replay", replay);
        }
        return replay;
    }

    private void PrepareStereoMods()
    {
        modReplayReason = reportedReplay = null;
        stereoNeedsLuma = false;
        foreach (var slot in stereoMods)
        foreach (var pass in slot)
        {
            stereoNeedsLuma |= pass.Decl.Reads.Contains(EnumVulkanStoryAttachment.Luma) ||
                pass.Decl.Writes.Contains(EnumVulkanStoryAttachment.Luma);
            string? cause = pass.Decl.StereoScope switch
            {
                VulkanStoryStereoScope.EyeLocal => null,
                VulkanStoryStereoScope.Ordered => "cross-pass ordering",
                VulkanStoryStereoScope.SharedEffects => "shared side effects",
                _ => "legacy Draw runs per eye; move shared effects to Prepare"
            };
            if (cause == null) continue;
            ReportMod(pass, "full stereo replay", cause);
            modReplayReason ??= $"mod {pass.ModId}/{pass.Decl.Name}: {cause}";
        }
    }

    internal bool StereoModsIncomplete(int eye) => stereoModsFailed || (eye == 1 && pendingMods.Count != 0);

    private void EndStereoMods()
    {
        stereoModsActive = false;
        pendingMods.Clear();
        completedMods.Clear();
        if (stereoModsVersion != VulkanStoryModPasses.Version)
        {
            stereoMods = [];
            stereoModsVersion = -1;
        }
    }

    private sealed class ModPassPlan
    {
        internal FrameBufferRef? Target;
        internal bool Runnable;
        internal string SkipReason = "";
        internal PassDeclaration Declaration = new();
    }

    private void InstallModPassHooks()
    {
        VulkanStoryModPasses.MotionBeginHook = BeginModMotionWriter;
        VulkanStoryModPasses.MotionEndHook = EndModMotionWriter;
    }

    private void RemoveModPassHooks()
    {
        if (VulkanStoryModPasses.MotionBeginHook?.Target == this) VulkanStoryModPasses.MotionBeginHook = null;
        if (VulkanStoryModPasses.MotionEndHook?.Target == this) VulkanStoryModPasses.MotionEndHook = null;
        VulkanStoryModPasses.Clear();
        ClearModPassPlans();
    }

    internal void ClearModPassPlans()
    {
        if (!stereoModsActive)
        {
            stereoMods = [];
            stereoModsVersion = -1;
        }
        modPassPlans.Clear();
        modPassFailuresLogged.Clear();
        modRenderStage = null;
        modMotionWriterActive = false;
        stageStatedDeclaration = null;
    }

    internal EnumRenderStage? EnterModRenderStage(EnumRenderStage stage)
    {
        var renderer = RequireDevice();
        ((VulkanStory.Contracts.ILatencyStageListener)renderer).OnFrameRenderStart();
        renderer.GpuMark(StageGpuLabel(stage, begin: true));
        EnumRenderStage? previous = modRenderStage;
        modRenderStage = stage;
        return previous;
    }

    internal void EndModRenderStage(EnumRenderStage stage, EnumRenderStage? previous)
    {
        try
        {
            var renderer = RequireDevice();
            renderer.EndStagePass();
            renderer.GpuMark(StageGpuLabel(stage, begin: false));
        }
        finally
        {
            modRenderStage = previous;
            stageStatedDeclaration = null;
        }
    }

    private string StageGpuLabel(EnumRenderStage stage, bool begin)
    {
        if (!stageGpuLabels.TryGetValue(stage, out var labels))
        {
            string name = stage.ToString();
            labels = ("stage_" + name, "after_" + name);
            stageGpuLabels.Add(stage, labels);
        }
        return begin ? labels.Begin : labels.After;
    }

    private PassDeclaration? StageDrawDeclaration()
    {
        if (modRenderStage is not { } stage) return null;
        if (stageStatedDeclaration?.FramebufferId == CurrentTargetId && stageStatedSlot == stage)
            return stageStatedDeclaration;
        PassFlags flags = stage is EnumRenderStage.Before or EnumRenderStage.ShadowFar or
            EnumRenderStage.ShadowFarDone or EnumRenderStage.ShadowNear or EnumRenderStage.ShadowNearDone or
            EnumRenderStage.Opaque or EnumRenderStage.OIT
            ? PassFlags.AllowSplit : PassFlags.OpenSampling | PassFlags.AllowSplit;
        stageStatedSlot = stage;
        stageStatedDeclaration = new PassDeclaration
        {
            Name = stage + "/" + (CurrentTargetId == PassDeclaration.DefaultFramebuffer
                ? "Default" : "fbo" + CurrentTargetId.ToString(CultureInfo.InvariantCulture)),
            FramebufferId = CurrentTargetId,
            ColorSlots = uint.MaxValue,
            Flags = flags,
        };
        return stageStatedDeclaration;
    }

    private bool BeginModMotionWriter(VulkanStoryMotionWriterDecl writer)
    {
        RequireDevice();
        if (aoTemporal == null || modRenderStage is not { } stage ||
            !VulkanStoryPassContract.IsMotionWindowSlot((EnumVulkanStoryPass)(int)stage)) return false;
        int target = CurrentTargetId;
        uint buffers = Stated.DrawBuffers(target);
        int[]? routes = Stated.CaptureDrawBufferRoutes(target);
        bool opened = BeginMotionWrite(aoTemporal, writer.Mode == EnumVulkanStoryMotionWrite.MotionOnly);
        if (opened)
        {
            modMotionFramebuffer = target;
            modMotionDrawBuffers = buffers;
            modMotionDrawRoutes = routes;
            modMotionWriterActive = true;
        }
        return opened;
    }

    private void EndModMotionWriter()
    {
        RequireDevice();
        if (!modMotionWriterActive) return;
        modMotionWriterActive = false;
        try { EndMotionWrite(); }
        finally { Stated.RestoreDrawBuffers(modMotionFramebuffer, modMotionDrawBuffers, modMotionDrawRoutes); modMotionDrawRoutes = null; }
    }

    /// <summary>Executes registrations for the current stage using validated attachment plans and restores render state after each callback.</summary>
    /// <param name="stage">Original render stage whose bracket just completed.</param>
    internal void RunModPasses(EnumRenderStage stage)
    {
        var renderer = RequireDevice();
        long version = stereoModsActive ? stereoModsVersion : VulkanStoryModPasses.Version;
        if (modPassRegistryVersion != version)
        {
            // Also release plans when the last pass was unregistered. No
            // PlanFor call follows an empty slot snapshot.
            modPassPlans.Clear();
            modPassFailuresLogged.Clear();
            modPassRegistryVersion = version;
        }
        VulkanStoryPassRegistration[] passes = stereoModsActive
            ? (uint)stage < (uint)stereoMods.Length ? stereoMods[(int)stage] : []
            : VulkanStoryModPasses.ForSlot((EnumVulkanStoryPass)(int)stage);
        if (passes.Length == 0) return;
        FrameBufferRef? saved = currentFramebuffer;
        PassDeclaration? outer = StatedPass;
        var viewport = Stated.Viewport;
        try
        {
            var batch = new SolidBatch();
            foreach (var registration in passes) RunModPass(registration, ref batch);
            FlushLeftSolids(ref batch);
        }
        finally
        {
            renderer.EndStagePass();
            StatedPass = outer;
            SetFramebuffer(saved, keepViewport: true);
            Stated.Viewport = viewport;
        }
    }

    // Adjacent, read-free opaque replacements share depth. Never combine across
    // a callback: a later group in the same slot replays at its original position.
    private struct SolidBatch()
    {
        internal int Layer = -1;
        internal int Target;
        internal bool Closed;
        internal bool Resolved;
    }

    private readonly float[] modLeftClip = new float[16], modRightClip = new float[16];
    private readonly NativePassDescription solidResolve = new()
    {
        Name = "Multiview/ModSolids", ColorSlots = 1, Flags = PassFlags.AllowSplit
    };
    private readonly AttachmentBlend[] solidBlend = [AttachmentBlend.Default];

    private bool ResolveSolids(int layer, int target, int eye)
    {
        solidResolve.FramebufferId = target;
        return RequireDevice().TryCompositeOpaqueLayer(layer, solidResolve, eye, solidBlend);
    }

    private void FlushLeftSolids(ref SolidBatch batch)
    {
        if (batch.Layer < 0 || batch.Closed) return;
        batch.Closed = true;
        if (!ResolveSolids(batch.Layer, batch.Target, 0))
        {
            stereoModsFailed = true;
            platform!.Logger.Error("VulkanStory: mod solid target changed during stereo slot; withholding frame");
        }
    }

    private void RunModPass(VulkanStoryPassRegistration registration, ref SolidBatch batch)
    {
        VulkanStoryPassDecl decl = registration.Decl;
        ModPassPlan plan = PlanFor(registration);
        if (!plan.Runnable)
        {
            ModPassesSkipped++;
            if (modPassFailuresLogged.Add(decl))
                platform!.Logger.Warning("VulkanStory mod pass '{0}' of {1} skipped: {2}", decl.Name, registration.ModId, plan.SkipReason);
            return;
        }
        int targetId = plan.Target?.FboId ?? PassDeclaration.DefaultFramebuffer;
        uint savedDrawBuffers = Stated.DrawBuffers(targetId);
        int[]? savedDrawRoutes = Stated.CaptureDrawBufferRoutes(targetId);
        var savedViewport = Stated.Viewport;
        bool motion = false;
        try
        {
            SetFramebuffer(plan.Target, keepViewport: true);
            Stated.SetDrawBuffers(targetId, plan.Declaration.ColorSlots);
            CurrentModPass = plan.Declaration.Name;
            StatedPass = plan.Declaration;
            int eye = stereoModsActive ? RequireDevice().TerrainEyeIndex : -1;
            int layer = -1;
            if (eye == 1)
            {
                if (!completedMods.Add(decl)) return;
                if (!pendingMods.Remove(decl, out layer))
                    throw new InvalidOperationException("No matching left-eye mod pass");
                if (layer >= 0)
                {
                    if (!batch.Closed)
                    {
                        batch.Closed = true;
                        batch.Resolved = ResolveSolids(layer, targetId, 1);
                    }
                    if (batch.Resolved)
                    {
                        ReportMod(registration, "Multiview viewMask=3", "opaque slot resolved for both eyes");
                        ModPassesRun++;
                        return;
                    }
                    ReportMod(registration, "isolated pass replay", "target changed");
                }
            }
            else if (eye == 0)
            {
                if (!pendingMods.TryAdd(decl, -1)) return;
                if (decl.StereoMesh == null) FlushLeftSolids(ref batch);
                decl.Prepare?.Invoke();
                if (opaqueSession != null)
                {
                    string? reason = batch.Closed || (batch.Layer >= 0 && batch.Target != targetId)
                        ? "ordered slot interruption" : TryStereoModMesh(decl, plan, batch.Layer);
                    if (reason == null)
                    {
                        PairWork.SolidDraws++;
                        if (batch.Layer < 0)
                        {
                            batch.Layer = terrainLayers++;
                            batch.Target = targetId;
                        }
                        pendingMods[decl] = batch.Layer;
                        ModPassesRun++;
                        return;
                    }
                    FlushLeftSolids(ref batch);
                    ReportMod(registration, "isolated pass replay", reason);
                }
            }
            if (decl.MotionWriter != null) motion = BeginModMotionWriter(decl.MotionWriter);
            if (eye < 0) decl.Draw(decl);
            else
            {
                var callback = decl.Clone();
                callback.Prepare = null;
                callback.Eye = eye;
                decl.Draw(callback);
            }
            ModPassesRun++;
        }
        catch (Exception error)
        {
            if (stereoModsActive) stereoModsFailed = true;
            if (modPassFailuresLogged.Add(decl))
                platform!.Logger.Error("VulkanStory mod pass '{0}' of {1} threw: {2}", decl.Name, registration.ModId, error);
        }
        finally
        {
            try { if (motion) EndModMotionWriter(); }
            finally
            {
                RequireDevice().EndStagePass();
                CurrentModPass = null;
                StatedPass = null;
                Stated.RestoreDrawBuffers(targetId, savedDrawBuffers, savedDrawRoutes);
                Stated.Viewport = savedViewport;
            }
        }
    }

    private string? TryStereoModMesh(VulkanStoryPassDecl decl, ModPassPlan plan, int layer)
    {
        if (decl.StereoMesh == null) return "single-eye draw callback";
        var session = opaqueSession!;
        if (!session.PrepareRightEntityView()) return "world camera unavailable";
        var solid = decl.StereoMesh();
        if (solid.Mesh is not VAO vao || vao.Disposed || vao.VaoId == 0) return "no retained mesh";
        var target = plan.Target!;
        var frame = session.Temporal.State;
        var projection = frame.CopyRasterProjection(EnumTemporalView.World, target.Width, target.Height);
        Mat4f.Mul(modLeftClip, projection, frame.CameraMatrixOrigin);
        Mat4f.Mul(modRightClip, session.RightWorld.Projection, session.RightWorld.View);
        return RequireDevice().DrawStereoSolid(MeshHandle(vao), target.FboId, layer < 0 ? terrainLayers : layer,
            plan.Declaration.Name, layer >= 0, modLeftClip, modRightClip, solid.Offset, solid.Color);
    }

    private ModPassPlan PlanFor(VulkanStoryPassRegistration registration)
    {
        // Keep both eye plans across alternating raster sets. Framebuffer recreation
        // and registration changes invalidate the entire set, not each eye switch.
        var key = (registration.Decl, platform!.FrameBuffers, FrameState.MotionAttachment);
        if (!modPassPlans.TryGetValue(key, out ModPassPlan? plan))
        {
            plan = BuildModPassPlan(registration);
            modPassPlans[key] = plan;
        }
        return plan;
    }

    /// <summary>Resolves the declared handles to the target, its colour slots and the read textures.</summary>
    private ModPassPlan BuildModPassPlan(VulkanStoryPassRegistration registration)
    {
        VulkanStoryPassDecl decl = registration.Decl;
        var plan = new ModPassPlan();
        EnumVulkanStoryTarget target = VulkanStoryPassContract.TargetOf(decl);
        int targetIndex = target switch
        {
            EnumVulkanStoryTarget.Primary => PrimaryIndex,
            EnumVulkanStoryTarget.Transparent => (int)EnumFrameBuffer.Transparent,
            _ => -1,
        };

        string targetName;
        uint colorSlots = 0;
        if (target == EnumVulkanStoryTarget.Default)
        {
            plan.Target = null;
            targetName = "Default";
            colorSlots = uint.MaxValue;
        }
        else
        {
            List<FrameBufferRef> buffers = platform!.FrameBuffers;
            FrameBufferRef? buffer = buffers != null && targetIndex >= 0 && targetIndex < buffers.Count ? buffers[targetIndex] : null;
            if (buffer == null)
            {
                plan.SkipReason = target + " does not exist";
                return plan;
            }
            plan.Target = buffer;
            targetName = targetIndex.ToString(CultureInfo.InvariantCulture);
            foreach (EnumVulkanStoryAttachment write in decl.Writes)
            {
                if (write == EnumVulkanStoryAttachment.PrimaryDepth)
                {
                    if (buffer.DepthTextureId <= 0)
                    {
                        plan.SkipReason = "PrimaryDepth does not exist";
                        return plan;
                    }
                    continue;
                }
                int slot = VulkanStoryPassContract.ColorSlotOf(write);
                if (slot < 0 || buffer.ColorTextureIds == null || slot >= buffer.ColorTextureIds.Length ||
                    buffer.ColorTextureIds[slot] <= 0 || (target == EnumVulkanStoryTarget.Primary && slot == FrameState.MotionAttachment))
                {
                    plan.SkipReason = write + " does not exist this session";
                    return plan;
                }
                colorSlots |= 1u << slot;
            }
            if (decl.MotionWriter != null)
            {
                // The window writes the motion attachment on top of the declared slots; without one
                // the begin call refuses and the draw falls back to camera reprojection.
                // Undeclared colour slots stay out of the scope even though the window's draw-buffer
                // mask names them, so a pass can still sample them (the final composition's shape).
                if (FrameState.MotionAttachment > -1) colorSlots |= 1u << FrameState.MotionAttachment;
            }
        }

        var reads = new List<int>();
        foreach (EnumVulkanStoryAttachment read in decl.Reads)
        {
            int id = TextureOf(read);
            if (id > 0 && !reads.Contains(id)) reads.Add(id);
        }

        plan.Declaration = new PassDeclaration
        {
            Name = "Mod/" + registration.ModId + "/" + decl.Name + "/" + targetName,
            FramebufferId = target == EnumVulkanStoryTarget.Default
                ? PassDeclaration.DefaultFramebuffer
                : plan.Target!.FboId,
            ColorSlots = colorSlots,
            Reads = reads.ToArray(),
            Flags = ModPassFlags,
        };
        plan.Runnable = true;
        return plan;
    }

    /// <summary>The texture behind a handle in the current framebuffer set, 0 when it does not exist.</summary>
    internal int TextureOf(EnumVulkanStoryAttachment attachment)
    {
        switch (attachment)
        {
        case EnumVulkanStoryAttachment.PrimaryMotion:
            return FrameState.MotionAttachment >= 0 ? ColourOf(PrimaryIndex, FrameState.MotionAttachment) : 0;
        case EnumVulkanStoryAttachment.PrimaryDepth:
            return DepthOf(PrimaryIndex);
        case EnumVulkanStoryAttachment.LiquidDepth:
            return DepthOf((int)EnumFrameBuffer.LiquidDepth);
        case EnumVulkanStoryAttachment.ShadowFarDepth:
            return DepthOf((int)EnumFrameBuffer.ShadowmapFar);
        case EnumVulkanStoryAttachment.ShadowNearDepth:
            return DepthOf((int)EnumFrameBuffer.ShadowmapNear);
        case EnumVulkanStoryAttachment.GodRays:
            return ColourOf(GodRaysIndex, 0);
        case EnumVulkanStoryAttachment.BloomLowRes:
            return ColourOf(BlurVerticalLowResIndex, 0);
        case EnumVulkanStoryAttachment.Luma:
            return ColourOf(LumaIndex, 0);
        case EnumVulkanStoryAttachment.SsaoBlurred:
            return ColourOf((int)EnumFrameBuffer.SSAOBlurVertical, 0);
        }
        EnumVulkanStoryTarget target = VulkanStoryPassContract.TargetOf(attachment);
        int slot = VulkanStoryPassContract.ColorSlotOf(attachment);
        if (slot < 0) return 0;
        if (target == EnumVulkanStoryTarget.Primary)
        {
            // Absent G-buffer: slot 2 is the motion attachment, which is not this handle.
            if (slot == FrameState.MotionAttachment) return 0;
            return ColourOf(PrimaryIndex, slot);
        }
        return target == EnumVulkanStoryTarget.Transparent ? ColourOf((int)EnumFrameBuffer.Transparent, slot) : 0;
    }

    private int ColourOf(int index, int slot)
    {
        List<FrameBufferRef> buffers = platform!.FrameBuffers;
        if (buffers == null || index < 0 || index >= buffers.Count) return 0;
        FrameBufferRef buffer = buffers[index];
        if (buffer?.ColorTextureIds == null || slot < 0 || slot >= buffer.ColorTextureIds.Length) return 0;
        return buffer.ColorTextureIds[slot];
    }

    private int DepthOf(int index)
    {
        List<FrameBufferRef> buffers = platform!.FrameBuffers;
        if (buffers == null || index < 0 || index >= buffers.Count || buffers[index] == null) return 0;
        return buffers[index].DepthTextureId;
    }
}
