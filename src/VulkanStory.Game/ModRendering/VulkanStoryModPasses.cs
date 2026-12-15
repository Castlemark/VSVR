#nullable disable
// Migrated from sources/VintagestoryApi/Client/Render/OptimumModPasses.cs
// at 386e0d05386d0b228b439d09aeca851428f7bbf3; owned by the mod, not injected into the game API.
using Vintagestory.API.Client;
using System;
using System.Collections.Generic;
using Vintagestory.API.Common;

namespace VulkanStory.Game.ModRendering
{
    /// <summary>
    /// The pass slots a mod may attach a declared pass to (Vulkan-native plan, Phase 5). The values
    /// equal <see cref="EnumRenderStage" />'s, so a slot is the stage whose renderers it runs after:
    /// the Vulkan platform runs every pass declared for a slot at the end of that stage's bracket,
    /// after the renderers registered through <c>RegisterRenderer</c>. The shadow stages are listed
    /// for completeness and refused by <see cref="VulkanStoryPassContract.Validate" />: their targets
    /// are not mod handles.
    /// </summary>
    public enum EnumVulkanStoryPass
    {
        Before = 0,
        Opaque = 1,
        OIT = 2,
        AfterOIT = 3,
        ShadowFar = 4,
        ShadowFarDone = 5,
        ShadowNear = 6,
        ShadowNearDone = 7,
        AfterPostProcessing = 8,
        AfterBlit = 9,
        Ortho = 10,
        AfterFinalComposition = 11,
        Done = 12,
    }

    /// <summary>
    /// Well-known attachment handles a declared pass reads or writes. The platform resolves each
    /// to the texture behind it for the current framebuffer set; a handle whose texture does not
    /// exist this session (the G-buffer with SSAO off, the motion attachment with TAA off) drops
    /// out of the reads, and a pass that writes one is skipped for the frame.
    /// </summary>
    public enum EnumVulkanStoryAttachment
    {
        None = 0,
        /// <summary>Primary colour 0: the lit scene.</summary>
        PrimaryColor = 1,
        /// <summary>Primary colour 1: glow.</summary>
        PrimaryGlow = 2,
        /// <summary>Primary colour 3: SSAO G-buffer position (SSAO on only).</summary>
        PrimaryGBufferPosition = 3,
        /// <summary>Primary colour 2: SSAO G-buffer normal (SSAO on only).</summary>
        PrimaryGBufferNormal = 4,
        /// <summary>
        /// The TAA motion attachment (TAA on only). Never a declared write: a pass writes it by
        /// declaring an <see cref="VulkanStoryMotionWriterDecl" />, which opens the motion window.
        /// </summary>
        PrimaryMotion = 5,
        /// <summary>Primary's depth, shared with Transparent.</summary>
        PrimaryDepth = 6,
        /// <summary>Transparent colour 0: OIT accumulation (RGBA16F).</summary>
        TransparentAccumulation = 7,
        /// <summary>Transparent colour 1: OIT revealage (R16F).</summary>
        TransparentRevealage = 8,
        /// <summary>Transparent colour 2: OIT glow.</summary>
        TransparentGlow = 9,
        /// <summary>The quarter-resolution liquid depth prepass. Read only.</summary>
        LiquidDepth = 10,
        /// <summary>The far shadow map. Read only.</summary>
        ShadowFarDepth = 11,
        /// <summary>The near shadow map. Read only.</summary>
        ShadowNearDepth = 12,
        /// <summary>The god-rays target. Read only.</summary>
        GodRays = 13,
        /// <summary>The low-resolution bloom blur. Read only.</summary>
        BloomLowRes = 14,
        /// <summary>The luma target. Read only.</summary>
        Luma = 15,
        /// <summary>The blurred ambient occlusion (SSAO on only). Read only.</summary>
        SsaoBlurred = 16,
        /// <summary>The window's colour. Write only.</summary>
        DefaultColor = 17,
    }

    /// <summary>The render target a set of written attachments belongs to.</summary>
    public enum EnumVulkanStoryTarget
    {
        None = 0,
        Primary = 1,
        Transparent = 2,
        Default = 3,
    }

    /// <summary>Which motion window a motion writer opens.</summary>
    public enum EnumVulkanStoryMotionWrite
    {
        /// <summary>Primary's default colour set plus the motion attachment (the draw shades and writes motion).</summary>
        WithColor = 0,
        /// <summary>The motion attachment alone (a velocity-only pass over geometry already shaded).</summary>
        MotionOnly = 1,
    }

    /// <summary>The draw callback of a declared pass. Render thread only.</summary>
    /// <param name="pass">Copied registration declaration for the current pass bracket.</param>
    /// <remarks>The adapter logs callback failures and restores pass state before continuing declared-pass processing.</remarks>
    public delegate void VulkanStoryPassDraw(VulkanStoryPassDecl pass);

    public enum VulkanStoryStereoScope
    {
        Unspecified,
        EyeLocal,
        Ordered,
        /// <summary>Requires Prepare for all shared effects. Draw renders one eye only.</summary>
        SharedEffects
    }

    /// <summary>Opaque XYZ triangle mesh, offset relative to EntityPlayer.CameraPos, linear RGB.</summary>
    public readonly record struct VulkanStoryOpaqueMesh(MeshRef Mesh, System.Numerics.Vector3 Offset,
        System.Numerics.Vector3 Color);

    /// <summary>
    /// A mod renderer's declaration that it writes motion for its draws, so its geometry does not
    /// ghost under TAA. The writer rules are those of <c>docs/vulkan.md</c> 3.2:
    /// <list type="bullet">
    /// <item>the shader writes <c>vec4(mv, reactive, writerDepth)</c> at
    /// <c>layout(location = TAAMOTIONLOCATION)</c> under <c>#if TAAMOTION &gt; 0</c> (both defines
    /// are stamped into every program);</item>
    /// <item><c>rg</c> is <c>previousPixel - currentPixel</c> in render pixels from unjittered
    /// projections; <c>b</c> is the reactive value in [0,1]; <c>a</c> is the window depth the draw
    /// puts in the depth buffer, including any depth offset;</item>
    /// <item>a draw that has no previous position still writes <c>b</c> and zeroes <c>rg</c> and
    /// <c>a</c>;</item>
    /// <item>the window is replace-blended and exists only inside the temporal window, on Primary,
    /// in <see cref="EnumVulkanStoryPass.Opaque" /> and <see cref="EnumVulkanStoryPass.AfterOIT" />; outside
    /// it the begin call refuses and the pixel falls back to camera reprojection.</item>
    /// </list>
    /// OpenGL ignores the declaration: the begin call returns false there.
    /// </summary>
    public sealed class VulkanStoryMotionWriterDecl
    {
        /// <summary>A name unique within the mod, for logs and traces.</summary>
        public string Name = "";

        /// <summary>Selects combined color/motion writes or a velocity-only motion pass; the registered writer is validated before opening.</summary>
        public EnumVulkanStoryMotionWrite Mode;

        internal VulkanStoryMotionWriterDecl Clone() => new VulkanStoryMotionWriterDecl { Name = Name, Mode = Mode };
    }

    /// <summary>
    /// A pass a mod declares on the Vulkan frame graph: its slot, the attachments it reads and
    /// writes by well-known handle, its draw callback and, optionally, the motion writer its draws
    /// are. A plain data holder: registration copies it, so later edits change nothing until it is
    /// registered again. OpenGL ignores it.
    /// </summary>
    public sealed class VulkanStoryPassDecl
    {
        /// <summary>A name unique within the mod; registering the same name again replaces the pass.</summary>
        public string Name = "";

        /// <summary>Original render stage after whose ordinary registered renderers this pass runs.</summary>
        public EnumVulkanStoryPass Slot;

        /// <summary>Attachments the draw samples. Pre-transitioned to shader-readable at pass entry.</summary>
        public EnumVulkanStoryAttachment[] Reads = Array.Empty<EnumVulkanStoryAttachment>();

        /// <summary>
        /// Attachments the draw writes, all on one target (<see cref="EnumVulkanStoryTarget" />).
        /// Colour attachments of that target that are not listed leave the rendering scope, so the
        /// pass may sample them. <see cref="EnumVulkanStoryAttachment.PrimaryDepth" /> is the only depth
        /// write and goes with the Primary or Transparent target.
        /// </summary>
        public EnumVulkanStoryAttachment[] Writes = Array.Empty<EnumVulkanStoryAttachment>();

        /// <summary>Render-thread callback executed inside the declared attachment scope; state restoration still runs if the callback throws.</summary>
        public VulkanStoryPassDraw Draw;

        /// <summary>Only EyeLocal permits isolation. Draw must perform rendering only.</summary>
        public VulkanStoryStereoScope StereoScope;
        /// <summary>Stereo-only shared update at this slot, once before either draw. Required for SharedEffects.</summary>
        public Action Prepare;
        /// <summary>Optional pure replacement for both eye draws. Draw remains the fallback.</summary>
        public System.Func<VulkanStoryOpaqueMesh> StereoMesh;
        /// <summary>Active Draw eye (0 or 1), or -1 outside stereo.</summary>
        public int Eye { get; internal set; } = -1;

        /// <summary>Non-null: the platform opens this motion window around <see cref="Draw" />.</summary>
        public VulkanStoryMotionWriterDecl MotionWriter;

        internal VulkanStoryPassDecl Clone() => new VulkanStoryPassDecl
        {
            Name = Name,
            Slot = Slot,
            Reads = Reads == null ? Array.Empty<EnumVulkanStoryAttachment>() : (EnumVulkanStoryAttachment[])Reads.Clone(),
            Writes = Writes == null ? Array.Empty<EnumVulkanStoryAttachment>() : (EnumVulkanStoryAttachment[])Writes.Clone(),
            Draw = Draw,
            StereoScope = StereoScope,
            Prepare = Prepare,
            StereoMesh = StereoMesh,
            MotionWriter = MotionWriter?.Clone(),
        };
    }

    /// <summary>One registered pass: the owning mod and its (copied) declaration.</summary>
    /// <remarks>The declaration is copied at registration. Consumers must treat returned registry declarations as read-only.</remarks>
    public sealed class VulkanStoryPassRegistration
    {
        public readonly string ModId;
        /// <summary>Copied declaration used by the registry; registration is required again to change the original submitted declaration.</summary>
        public readonly VulkanStoryPassDecl Decl;

        internal VulkanStoryPassRegistration(string modId, VulkanStoryPassDecl decl)
        {
            ModId = modId;
            Decl = decl;
        }
    }

    /// <summary>The rules a declaration must satisfy, shared by registration and the platform.</summary>
    public static class VulkanStoryPassContract
    {
        /// <summary>The target a handle belongs to as an attachment; None for read-only handles.</summary>
        public static EnumVulkanStoryTarget TargetOf(EnumVulkanStoryAttachment attachment)
        {
            switch (attachment)
            {
            case EnumVulkanStoryAttachment.PrimaryColor:
            case EnumVulkanStoryAttachment.PrimaryGlow:
            case EnumVulkanStoryAttachment.PrimaryGBufferNormal:
            case EnumVulkanStoryAttachment.PrimaryGBufferPosition:
            case EnumVulkanStoryAttachment.PrimaryMotion:
                return EnumVulkanStoryTarget.Primary;
            case EnumVulkanStoryAttachment.TransparentAccumulation:
            case EnumVulkanStoryAttachment.TransparentRevealage:
            case EnumVulkanStoryAttachment.TransparentGlow:
                return EnumVulkanStoryTarget.Transparent;
            case EnumVulkanStoryAttachment.DefaultColor:
                return EnumVulkanStoryTarget.Default;
            default:
                return EnumVulkanStoryTarget.None;
            }
        }

        /// <summary>The colour slot of a target attachment, -1 for depth and read-only handles (motion: -1, it moves).</summary>
        /// <param name="attachment">Well-known attachment handle.</param>
        /// <returns>Fixed color slot or -1 for depth, read-only and dynamically placed motion attachments.</returns>
        public static int ColorSlotOf(EnumVulkanStoryAttachment attachment)
        {
            switch (attachment)
            {
            case EnumVulkanStoryAttachment.PrimaryColor:
            case EnumVulkanStoryAttachment.TransparentAccumulation:
            case EnumVulkanStoryAttachment.DefaultColor:
                return 0;
            case EnumVulkanStoryAttachment.PrimaryGlow:
            case EnumVulkanStoryAttachment.TransparentRevealage:
                return 1;
            case EnumVulkanStoryAttachment.PrimaryGBufferNormal:
            case EnumVulkanStoryAttachment.TransparentGlow:
                return 2;
            case EnumVulkanStoryAttachment.PrimaryGBufferPosition:
                return 3;
            default:
                return -1;
            }
        }

        /// <summary>Identifies the supported depth handles.</summary>
        /// <param name="attachment">Well-known attachment handle.</param>
        /// <returns>True for primary, liquid or shadow depth.</returns>
        public static bool IsDepth(EnumVulkanStoryAttachment attachment) =>
            attachment == EnumVulkanStoryAttachment.PrimaryDepth || attachment == EnumVulkanStoryAttachment.LiquidDepth ||
            attachment == EnumVulkanStoryAttachment.ShadowFarDepth || attachment == EnumVulkanStoryAttachment.ShadowNearDepth;

        /// <summary>The slots inside the temporal window where Primary is the drawn target.</summary>
        public static bool IsMotionWindowSlot(EnumVulkanStoryPass slot) =>
            slot == EnumVulkanStoryPass.Opaque || slot == EnumVulkanStoryPass.AfterOIT;

        /// <summary>The slots that run on the window after the scene was blitted.</summary>
        public static bool IsDefaultTargetSlot(EnumVulkanStoryPass slot) =>
            slot == EnumVulkanStoryPass.AfterBlit || slot == EnumVulkanStoryPass.Ortho || slot == EnumVulkanStoryPass.Done;

        /// <summary>The target a declaration draws into; None when it names none or several.</summary>
        public static EnumVulkanStoryTarget TargetOf(VulkanStoryPassDecl decl)
        {
            if (decl == null) return EnumVulkanStoryTarget.None;
            EnumVulkanStoryTarget target = EnumVulkanStoryTarget.None;
            bool depth = false;
            if (decl.Writes != null)
            {
                foreach (EnumVulkanStoryAttachment write in decl.Writes)
                {
                    if (write == EnumVulkanStoryAttachment.PrimaryDepth)
                    {
                        depth = true;
                        continue;
                    }
                    EnumVulkanStoryTarget of = TargetOf(write);
                    if (of == EnumVulkanStoryTarget.None) return EnumVulkanStoryTarget.None;
                    if (target != EnumVulkanStoryTarget.None && target != of) return EnumVulkanStoryTarget.None;
                    target = of;
                }
            }
            if (target == EnumVulkanStoryTarget.None && (depth || decl.MotionWriter != null)) target = EnumVulkanStoryTarget.Primary;
            return target;
        }

        /// <summary>Checks a declaration against the contract; false with the first broken rule.</summary>
        /// <param name="decl">Declaration to inspect; no registration or graphics mutation occurs.</param>
        /// <param name="reason">First broken rule on failure; null after success.</param>
        /// <returns>True when the declared contract is accepted.</returns>
        public static bool Validate(VulkanStoryPassDecl decl, out string reason)
        {
            reason = null;
            if (decl == null) { reason = "the declaration is null"; return false; }
            if (string.IsNullOrWhiteSpace(decl.Name)) { reason = "a pass needs a name"; return false; }
            if (decl.Draw == null) { reason = "pass '" + decl.Name + "' has no draw callback"; return false; }
            if (!Enum.IsDefined(typeof(EnumVulkanStoryPass), decl.Slot)) { reason = "pass '" + decl.Name + "' names no slot"; return false; }
            if (decl.Slot == EnumVulkanStoryPass.ShadowFar || decl.Slot == EnumVulkanStoryPass.ShadowFarDone ||
                decl.Slot == EnumVulkanStoryPass.ShadowNear || decl.Slot == EnumVulkanStoryPass.ShadowNearDone)
            {
                reason = "pass '" + decl.Name + "': the shadow stages draw the shadow maps, which are not mod targets";
                return false;
            }

            EnumVulkanStoryAttachment[] writes = decl.Writes ?? Array.Empty<EnumVulkanStoryAttachment>();
            EnumVulkanStoryAttachment[] reads = decl.Reads ?? Array.Empty<EnumVulkanStoryAttachment>();
            if (!Enum.IsDefined(typeof(VulkanStoryStereoScope), decl.StereoScope))
            {
                reason = "unknown stereo scope";
                return false;
            }
            if (decl.StereoScope == VulkanStoryStereoScope.SharedEffects && decl.Prepare == null)
            {
                reason = "SharedEffects requires Prepare for once-per-pair updates and a render-only Draw";
                return false;
            }
            if (decl.StereoMesh != null && (decl.StereoScope != VulkanStoryStereoScope.EyeLocal ||
                !IsMotionWindowSlot(decl.Slot) || reads.Length != 0 || decl.MotionWriter != null ||
                writes.Length != 2 || Array.IndexOf(writes, EnumVulkanStoryAttachment.PrimaryColor) < 0 ||
                Array.IndexOf(writes, EnumVulkanStoryAttachment.PrimaryDepth) < 0))
            {
                reason = "StereoMesh requires eye-local Opaque or AfterOIT, only PrimaryColor and PrimaryDepth writes, no reads or motion writer";
                return false;
            }
            if (writes.Length == 0 && decl.MotionWriter == null)
            {
                reason = "pass '" + decl.Name + "' writes nothing";
                return false;
            }
            foreach (EnumVulkanStoryAttachment write in writes)
            {
                if (write == EnumVulkanStoryAttachment.None || !Enum.IsDefined(typeof(EnumVulkanStoryAttachment), write))
                {
                    reason = "pass '" + decl.Name + "' writes an unknown attachment";
                    return false;
                }
                if (write == EnumVulkanStoryAttachment.PrimaryMotion)
                {
                    reason = "pass '" + decl.Name + "' writes PrimaryMotion directly; declare a MotionWriter instead";
                    return false;
                }
                if (write != EnumVulkanStoryAttachment.PrimaryDepth && TargetOf(write) == EnumVulkanStoryTarget.None)
                {
                    reason = "pass '" + decl.Name + "' writes " + write + ", which is read only";
                    return false;
                }
            }
            foreach (EnumVulkanStoryAttachment read in reads)
            {
                if (read == EnumVulkanStoryAttachment.None || !Enum.IsDefined(typeof(EnumVulkanStoryAttachment), read))
                {
                    reason = "pass '" + decl.Name + "' reads an unknown attachment";
                    return false;
                }
                if (read == EnumVulkanStoryAttachment.DefaultColor)
                {
                    reason = "pass '" + decl.Name + "' reads DefaultColor, which is write only";
                    return false;
                }
                if (Array.IndexOf(writes, read) >= 0)
                {
                    reason = "pass '" + decl.Name + "' reads and writes " + read + " (a feedback loop)";
                    return false;
                }
            }

            EnumVulkanStoryTarget target = TargetOf(decl);
            if (target == EnumVulkanStoryTarget.None)
            {
                reason = "pass '" + decl.Name + "' writes attachments of more than one target";
                return false;
            }
            if (target == EnumVulkanStoryTarget.Default)
            {
                if (Array.IndexOf(writes, EnumVulkanStoryAttachment.PrimaryDepth) >= 0)
                {
                    reason = "pass '" + decl.Name + "' writes PrimaryDepth on the default target";
                    return false;
                }
                if (!IsDefaultTargetSlot(decl.Slot))
                {
                    reason = "pass '" + decl.Name + "' writes DefaultColor in " + decl.Slot + "; only AfterBlit, Ortho and Done draw on the window";
                    return false;
                }
            }
            else if (IsDefaultTargetSlot(decl.Slot))
            {
                reason = "pass '" + decl.Name + "' writes " + target + " in " + decl.Slot + ", after the scene was blitted";
                return false;
            }

            if (decl.MotionWriter != null && !ValidateMotionWriter(decl.MotionWriter, out reason, decl.Slot, target))
            {
                reason = "pass '" + decl.Name + "': " + reason;
                return false;
            }
            return true;
        }

        /// <summary>
        /// Checks a motion writer. With a slot and target (a writer on a declared pass) the window
        /// rules are checked too; a renderer's writer is checked against them at begin time.
        /// </summary>
        /// <param name="writer">Motion writer declaration.</param>
        /// <param name="reason">First invalid rule on failure; null after success.</param>
        /// <param name="slot">Optional declared stage; ordinary renderer writers are checked at begin time.</param>
        /// <param name="target">Target the writer would draw into; only Primary is accepted.</param>
        /// <returns>True for a supported writer/window contract.</returns>
        public static bool ValidateMotionWriter(VulkanStoryMotionWriterDecl writer, out string reason,
            EnumVulkanStoryPass? slot = null, EnumVulkanStoryTarget target = EnumVulkanStoryTarget.Primary)
        {
            reason = null;
            if (writer == null) { reason = "the motion writer is null"; return false; }
            if (string.IsNullOrWhiteSpace(writer.Name)) { reason = "a motion writer needs a name"; return false; }
            if (!Enum.IsDefined(typeof(EnumVulkanStoryMotionWrite), writer.Mode)) { reason = "motion writer '" + writer.Name + "' has an unknown mode"; return false; }
            if (slot.HasValue && !IsMotionWindowSlot(slot.Value))
            {
                reason = "motion writer '" + writer.Name + "' in " + slot.Value + ": the motion window exists only in Opaque and AfterOIT";
                return false;
            }
            if (target != EnumVulkanStoryTarget.Primary)
            {
                reason = "motion writer '" + writer.Name + "' draws into " + target + "; the motion attachment is Primary's";
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// The registry of mod-declared passes and motion writers (Vulkan-native plan, Phase 5). Stored
    /// per mod; everything a mod registered is removed when the client leaves the world (mods unload
    /// with it), or earlier through <see cref="UnregisterMod" />. The Vulkan platform reads
    /// <see cref="ForSlot" /> at each stage's end and installs the motion hooks; OpenGL reads nothing,
    /// so on OpenGL registration succeeds and has no effect.
    ///
    /// Register from the main (render) thread, typically in <c>StartClientSide</c>.
    /// </summary>
    public static class VulkanStoryModPasses
    {
        private sealed class ModEntry
        {
            public readonly string ModId;
            public readonly List<VulkanStoryPassRegistration> Passes = new List<VulkanStoryPassRegistration>();
            public readonly List<VulkanStoryMotionWriterDecl> Writers = new List<VulkanStoryMotionWriterDecl>();
            public ICoreClientAPI Api;

            public ModEntry(string modId) => ModId = modId;

            public void OnLeaveWorld() => UnregisterMod(ModId);
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, ModEntry> Mods = new Dictionary<string, ModEntry>(StringComparer.Ordinal);
        private static readonly VulkanStoryPassRegistration[][] Slots = new VulkanStoryPassRegistration[13][];
        private static readonly VulkanStoryPassRegistration[] Empty = Array.Empty<VulkanStoryPassRegistration>();
        private static bool dirty = true;
        private static long version;

        /// <summary>
        /// Installed by the Vulkan platform while its graphics are up; null on OpenGL. Opens the
        /// motion window for a registered writer and returns whether it opened.
        /// </summary>
        internal static System.Func<VulkanStoryMotionWriterDecl, bool> MotionBeginHook;

        /// <summary>Installed with <see cref="MotionBeginHook" />: closes the window it opened.</summary>
        internal static Action MotionEndHook;

        /// <summary>Changes on every registration change.</summary>
        public static long Version
        {
            get { lock (Gate) return version; }
        }

        /// <summary>Registered passes over all mods.</summary>
        public static int PassCount
        {
            get
            {
                lock (Gate)
                {
                    int count = 0;
                    foreach (ModEntry entry in Mods.Values) count += entry.Passes.Count;
                    return count;
                }
            }
        }

        /// <summary>
        /// Registers (or replaces, by name) a pass for <paramref name="modId" />. False with the
        /// broken rule when the declaration does not satisfy <see cref="VulkanStoryPassContract.Validate" />.
        /// </summary>
        /// <param name="capi">Original client API used for automatic LeaveWorld cleanup.</param>
        /// <param name="modId">Nonempty owning mod identifier; together with the declaration name, selects the registration to replace.</param>
        /// <param name="decl">Declaration whose arrays and optional motion writer are copied.</param>
        /// <param name="reason">Broken contract rule on failure; null after success.</param>
        /// <returns>True after registration; false after contract refusal.</returns>
        /// <remarks>Register from the main/render thread. Null API and empty mod identifiers throw before validation; OpenGL registration has no draw effect.</remarks>
        public static bool Register(ICoreClientAPI capi, string modId, VulkanStoryPassDecl decl, out string reason)
        {
            if (capi == null) throw new ArgumentNullException(nameof(capi));
            if (string.IsNullOrWhiteSpace(modId)) throw new ArgumentException("a mod id is required", nameof(modId));
            if (!VulkanStoryPassContract.Validate(decl, out reason)) return false;

            VulkanStoryPassDecl copy = decl.Clone();
            lock (Gate)
            {
                ModEntry entry = EntryFor(capi, modId);
                for (int i = 0; i < entry.Passes.Count; i++)
                {
                    if (entry.Passes[i].Decl.Name == copy.Name)
                    {
                        entry.Passes.RemoveAt(i);
                        break;
                    }
                }
                entry.Passes.Add(new VulkanStoryPassRegistration(modId, copy));
                Changed();
            }
            return true;
        }

        /// <summary>
        /// Registers a motion writer a <c>RegisterRenderer</c> renderer opens around its own draws
        /// with <see cref="BeginMotionWriter" />. The same instance is what Begin takes.
        /// </summary>
        /// <param name="capi">Original client API used for LeaveWorld cleanup.</param>
        /// <param name="modId">Nonempty owning mod identifier.</param>
        /// <param name="writer">Writer instance later passed to BeginMotionWriter.</param>
        /// <param name="reason">Broken writer rule on failure; null after success.</param>
        /// <returns>True when registered; false after validation refusal.</returns>
        /// <remarks>This writer is retained by reference; register and open on the render thread.</remarks>
        public static bool RegisterMotionWriter(ICoreClientAPI capi, string modId, VulkanStoryMotionWriterDecl writer, out string reason)
        {
            if (capi == null) throw new ArgumentNullException(nameof(capi));
            if (string.IsNullOrWhiteSpace(modId)) throw new ArgumentException("a mod id is required", nameof(modId));
            if (!VulkanStoryPassContract.ValidateMotionWriter(writer, out reason)) return false;
            lock (Gate)
            {
                ModEntry entry = EntryFor(capi, modId);
                if (!entry.Writers.Contains(writer)) entry.Writers.Add(writer);
                Changed();
            }
            return true;
        }

        /// <summary>Removes one pass of a mod; false when it had none of that name.</summary>
        /// <param name="modId">Owning mod identifier.</param>
        /// <param name="passName">Registered pass name.</param>
        /// <returns>True after removal; false when no matching entry exists.</returns>
        public static bool Unregister(string modId, string passName)
        {
            lock (Gate)
            {
                if (modId == null || !Mods.TryGetValue(modId, out ModEntry entry)) return false;
                for (int i = 0; i < entry.Passes.Count; i++)
                {
                    if (entry.Passes[i].Decl.Name != passName) continue;
                    entry.Passes.RemoveAt(i);
                    Changed();
                    return true;
                }
                return false;
            }
        }

        /// <summary>Removes everything a mod registered and detaches from its API's LeaveWorld.</summary>
        /// <param name="modId">Owning mod identifier.</param>
        public static void UnregisterMod(string modId)
        {
            ModEntry entry;
            lock (Gate)
            {
                if (modId == null || !Mods.TryGetValue(modId, out entry)) return;
                Mods.Remove(modId);
                Changed();
                // LeaveWorld may be followed only by menu frames, with no stage
                // asking ForSlot again. Release cached callback/API references now.
                Rebuild();
            }
            IClientEventAPI events = entry.Api?.Event;
            if (events != null) events.LeaveWorld -= entry.OnLeaveWorld;
        }

        // Fallback cleanup on original client disposal as well as LeaveWorld.
        internal static void Clear()
        {
            foreach (string modId in RegisteredMods()) UnregisterMod(modId);
        }

        /// <summary>The mods with at least one registration, for diagnostics.</summary>
        /// <returns>Fresh array of registry keys.</returns>
        public static string[] RegisteredMods()
        {
            lock (Gate)
            {
                var ids = new string[Mods.Count];
                Mods.Keys.CopyTo(ids, 0);
                return ids;
            }
        }

        /// <summary>
        /// The passes declared for a slot, in registration order (mods by first registration).
        /// The array is shared and rebuilt only when a registration changes; never modify it.
        /// </summary>
        /// <param name="slot">Declared pass stage.</param>
        /// <returns>Shared cached array, or an empty array for an unsupported index.</returns>
        /// <remarks>Treat both the returned array and registration declarations as read-only; registration changes rebuild the cache.</remarks>
        public static VulkanStoryPassRegistration[] ForSlot(EnumVulkanStoryPass slot)
        {
            int index = (int)slot;
            if (index < 0 || index >= Slots.Length) return Empty;
            lock (Gate)
            {
                if (dirty) Rebuild();
                return Slots[index];
            }
        }

        /// <summary>Whether <paramref name="writer" /> is registered for any mod.</summary>
        /// <returns>True only for a registered instance.</returns>
        public static bool IsRegisteredWriter(VulkanStoryMotionWriterDecl writer)
        {
            if (writer == null) return false;
            lock (Gate)
            {
                foreach (ModEntry entry in Mods.Values)
                {
                    if (entry.Writers.Contains(writer)) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Opens the motion window for a registered writer around a renderer's draws. False when the
        /// window did not open (OpenGL, TAA off, outside Opaque/AfterOIT, Primary not bound, an
        /// unregistered writer); then do not call <see cref="EndMotionWriter" />.
        /// </summary>
        /// <param name="writer">Exact registered writer instance.</param>
        /// <returns>True when opened; call EndMotionWriter in finally only after true.</returns>
        /// <remarks>Inactive routing, a closed temporal window, incompatible target/stage or an unregistered writer returns false.</remarks>
        public static bool BeginMotionWriter(VulkanStoryMotionWriterDecl writer)
        {
            System.Func<VulkanStoryMotionWriterDecl, bool> hook = MotionBeginHook;
            return hook != null && IsRegisteredWriter(writer) && hook(writer);
        }

        /// <summary>Closes the window a true <see cref="BeginMotionWriter" /> opened.</summary>
        /// <remarks>Call from the render thread in finally after a successful begin; do not call for a refused begin.</remarks>
        public static void EndMotionWriter()
        {
            Action hook = MotionEndHook;
            if (hook != null) hook();
        }

        private static ModEntry EntryFor(ICoreClientAPI capi, string modId)
        {
            if (!Mods.TryGetValue(modId, out ModEntry entry))
            {
                entry = new ModEntry(modId);
                Mods.Add(modId, entry);
            }
            if (entry.Api == null)
            {
                entry.Api = capi;
                IClientEventAPI events = capi.Event;
                if (events != null) events.LeaveWorld += entry.OnLeaveWorld;
            }
            return entry;
        }

        private static void Changed()
        {
            dirty = true;
            version++;
        }

        internal static VulkanStoryPassRegistration[][] StereoSnapshot(ref long previous,
            VulkanStoryPassRegistration[][] cached)
        {
            lock (Gate)
            {
                if (previous == version) return cached;
                if (dirty) Rebuild();
                var snapshot = new VulkanStoryPassRegistration[Slots.Length][];
                for (int i = 0; i < Slots.Length; i++)
                    snapshot[i] = Array.ConvertAll(Slots[i], r => new VulkanStoryPassRegistration(r.ModId, r.Decl.Clone()));
                previous = version;
                return snapshot;
            }
        }

        private static void Rebuild()
        {
            var lists = new List<VulkanStoryPassRegistration>[Slots.Length];
            foreach (ModEntry entry in Mods.Values)
            {
                foreach (VulkanStoryPassRegistration registration in entry.Passes)
                {
                    int slot = (int)registration.Decl.Slot;
                    (lists[slot] ??= new List<VulkanStoryPassRegistration>()).Add(registration);
                }
            }
            for (int i = 0; i < Slots.Length; i++) Slots[i] = lists[i] == null ? Empty : lists[i].ToArray();
            dirty = false;
        }
    }

    /// <summary>The client-API entry points: <c>capi.RegisterVulkanStoryPass(this, decl)</c> from a mod system.</summary>
    public static class VulkanStoryModRenderExtensions
    {
        /// <summary>The id registrations of a mod system are stored under: its mod id, else its assembly name.</summary>
        /// <param name="system">Owning original ModSystem.</param>
        /// <returns>Mod ID when available; otherwise the system assembly name.</returns>
        public static string VulkanStoryModId(ModSystem system)
        {
            if (system == null) throw new ArgumentNullException(nameof(system));
            string id = system.Mod?.Info?.ModID;
            return string.IsNullOrWhiteSpace(id) ? system.GetType().Assembly.GetName().Name : id;
        }

        /// <summary>Registers a copied pass using the owning ModSystem identifier.</summary>
        /// <param name="capi">Original client API.</param>
        /// <param name="system">Owning mod system.</param>
        /// <param name="decl">Pass declaration to copy and validate.</param>
        /// <param name="reason">Contract refusal detail on failure; null on success.</param>
        /// <returns>Whether registration succeeded.</returns>
        public static bool RegisterVulkanStoryPass(this ICoreClientAPI capi, ModSystem system, VulkanStoryPassDecl decl, out string reason) =>
            VulkanStoryModPasses.Register(capi, VulkanStoryModId(system), decl, out reason);

        /// <summary>Registers the exact writer instance using the owning ModSystem identifier.</summary>
        /// <param name="capi">Original client API.</param>
        /// <param name="system">Owning mod system.</param>
        /// <param name="writer">Motion writer instance later opened around draws.</param>
        /// <param name="reason">Contract refusal detail on failure; null on success.</param>
        /// <returns>Whether registration succeeded.</returns>
        public static bool RegisterVulkanStoryMotionWriter(this ICoreClientAPI capi, ModSystem system, VulkanStoryMotionWriterDecl writer, out string reason) =>
            VulkanStoryModPasses.RegisterMotionWriter(capi, VulkanStoryModId(system), writer, out reason);

        /// <summary>Removes every pass and motion writer registered for the supplied mod system.</summary>
        /// <param name="capi">Original client API extension receiver.</param>
        /// <param name="system">Owning mod system.</param>
        public static void UnregisterVulkanStoryPasses(this ICoreClientAPI capi, ModSystem system) =>
            VulkanStoryModPasses.UnregisterMod(VulkanStoryModId(system));
    }
}
