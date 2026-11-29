using System;
using System.Collections.Generic;
using VulkanStory.Render.Vulkan.Core;
using Silk.NET.Vulkan;

namespace VulkanStory.Render.Vulkan.Graph;

/// <summary>How a declared pass treats sampling and scope splits.</summary>
[Flags]
public enum PassFlags
{
    None = 0,

    /// <summary>
    /// Mod-hosted stages sample what they like: at pass entry every render-target
    /// texture outside the pass's attachments that is not already shader-readable
    /// moves to SHADER_READ_ONLY_OPTIMAL, so an undeclared read does not split.
    /// </summary>
    OpenSampling = 1,

    /// <summary>
    /// A split (a second vkCmdBeginRendering inside the pass) is expected here and
    /// is not traced as a declaration violation. It is still counted.
    /// </summary>
    AllowSplit = 2,
}

/// <summary>
/// One pass as the platform declares it: the target, which of its colour slots
/// take part (the rest are null attachments, so they can be sampled), what it
/// reads, which slots it overwrites completely every frame (transient for the
/// plan), and its sampling policy. Depth follows the target: the scope holds the
/// bound depth attachment, writable or read-only as the draws need.
/// </summary>
public sealed class PassDeclaration
{
    /// <summary>The bound framebuffer; <see cref="DefaultFramebuffer" /> for the default target.</summary>
    public const int BoundFramebuffer = 0;

    public const int DefaultFramebuffer = -1;

    public string Name = "";

    /// <summary>Render target id; <see cref="BoundFramebuffer" /> declares on whatever is bound.</summary>
    public int FramebufferId = BoundFramebuffer;

    /// <summary>Bit i: colour slot i is an attachment of the pass. Default: every bound slot.</summary>
    public uint ColorSlots = uint.MaxValue;

    /// <summary>Texture ids the pass samples (not its own attachments), pre-transitioned at pass entry.</summary>
    public int[] Reads = Array.Empty<int>();

    /// <summary>
    /// Bit i: colour slot i is plainly written over its whole extent by the pass
    /// and never needed from a previous frame, so an exactly matching plan may
    /// load it DONT_CARE.
    /// </summary>
    public uint TransientSlots;

    public PassFlags Flags;
}

/// <summary>A clear issued with no pass open, waiting for the next use of its image.</summary>
internal readonly record struct PendingClear(VulkanTexture Texture, uint Layer, bool Depth, float R, float G, float B, float A, uint MipLevel = 0);

/// <summary>
/// The streaming frame graph (Vulkan-native plan, Phase 2 step 2). The client's
/// frame is imperative, so passes are declared and recorded in frame order as they
/// happen: <see cref="RenderTargetManager" /> asks for a pass index when a pass
/// opens its one rendering scope (<see cref="OpenRasterPass" />), and the load ops come
/// from the <see cref="FramePlan" /> solved from the previous frame, applied only
/// while every pass so far matches it exactly. Store ops stay STORE: a streaming
/// recorder cannot know that the rest of the frame will still match (see
/// <see cref="FramePlan" />).
///
/// It also holds the clears issued with no pass open (clear promotion): they become
/// LOAD_OP_CLEAR on the next scope that attaches the image, or a standalone clear
/// command when something else touches the image first.
///
/// <c>VULKANSTORY_VULKAN_FRAMEGRAPH=0</c> turns all of it off and keeps the scope
/// inference path exactly as it was. Render thread only.
/// </summary>
internal sealed class FrameGraph
{
    public const string Variable = "VULKANSTORY_VULKAN_FRAMEGRAPH";

    /// <summary>Whether the frame graph is enabled; only an explicit zero disables it.</summary>
    public static bool EnabledByEnvironment => Environment.GetEnvironmentVariable(Variable) != "0";

    /// <summary>Change only between frames.</summary>
    public bool Enabled { get; set; } = EnabledByEnvironment;

    private readonly Dictionary<string, int> _names = new(StringComparer.Ordinal);
    private readonly List<PassSignature> _frame = new();
    private const int SignatureScratchLimit = 1024;
    private readonly List<PassSignature?> _rasterScratch = new();
    private readonly List<PassSignature?> _computeScratch = new();
    private readonly List<AttachmentUse> _computeUses = new();
    private readonly List<int> _computeReads = new();
    private readonly List<PendingClear> _pending = new();

    // The plans of the last two frames: the TAA history ping-pong makes every frame's
    // signature differ from the one before it but equal to the one before that.
    private readonly FramePlan?[] _plans = new FramePlan?[2];
    private readonly bool[] _prefixMatches = { true, true };

    // Totals for tests; VulkanStats carries the interval counters.
    public long Passes { get; private set; }
    public long DeclaredPasses { get; private set; }
    public long Splits { get; private set; }
    public long UndeclaredSplits { get; private set; }
    public long PlanHits { get; private set; }
    public long PlanMisses { get; private set; }
    public long InPassClears { get; private set; }
    public long PromotedClears { get; private set; }
    public long StandaloneClears { get; private set; }
    public long PlannedDontCareLoads { get; private set; }
    public long ComputePasses { get; private set; }
    public long Dispatches { get; private set; }

    /// <summary>Passes opened in the frame being recorded.</summary>
    public int PassesThisFrame => _frame.Count;

    /// <summary>The plan solved from the previous frame, null before the first frame ended.</summary>
    public FramePlan? Plan => _plans[0];

    /// <summary>Whether every pass opened so far this frame matches one of the last two plans.</summary>
    public bool PrefixMatchesPlan => _prefixMatches[0] || _prefixMatches[1];

    /// <summary>Interns a pass name into the graph's stable integer name table.</summary>
    public int NameId(string name)
    {
        if (!_names.TryGetValue(name, out int id))
        {
            id = _names.Count;
            _names.Add(name, id);
        }
        return id;
    }

    /// <summary>
    /// A pass opens its scope: records its signature and returns its index in the
    /// frame. <paramref name="declared" /> is false for a scope no declaration
    /// covered (the inference path inside a graph frame).
    /// </summary>
    public int OpenRasterPass(int nameId, List<AttachmentUse> attachments, int[]? reads, int width, int height,
        int formatsId, bool declared)
    {
        PassSignature signature = GetScratchSignature(_rasterScratch);
        signature.NameId = nameId;
        signature.Width = width;
        signature.Height = height;
        signature.FormatsId = formatsId;
        if (signature.Attachments.Length != attachments.Count)
            signature.Attachments = new AttachmentUse[attachments.Count];
        attachments.CopyTo(signature.Attachments);
        int readCount = reads?.Length ?? 0;
        if (signature.Reads.Length != readCount)
            signature.Reads = readCount == 0 ? Array.Empty<int>() : new int[readCount];
        reads?.CopyTo(signature.Reads, 0);
        return OpenPass(signature, declared);
    }

    public int OpenPass(PassSignature signature, bool declared)
    {
        int index = RecordPass(signature);
        Passes++;
        if (declared) DeclaredPasses++;
        VulkanStats.NotePass();
        if (RenderTrace.Enabled)
        {
            RenderTrace.Write("pass " + index + " name=" + signature.NameId + " attachments=" + signature.Attachments.Length +
                " reads=" + signature.Reads.Length + " " + signature.Width + "x" + signature.Height +
                " plan=" + (PrefixMatchesPlan ? "match" : "conservative"));
        }
        return index;
    }

    /// <summary>
    /// A compute pass was recorded: counted, and, while the graph is on, its signature
    /// (storage writes as attachment uses, reads as reads) joins the frame so the plan
    /// sees the dispatch's writes and reads between the raster passes around it. It opens
    /// no scope, so it is not one of <see cref="Passes" />.
    /// </summary>
    public int OpenComputePass(int nameId, ComputePassDeclaration pass, Func<int, ComputeImageInfo?> image)
    {
        ComputePasses++;
        VulkanStats.NoteComputePass();
        if (!Enabled) return -1;

        PassSignature signature = GetScratchSignature(_computeScratch);
        ComputePassPlanner.FillSignature(signature, nameId, pass, image, _computeUses, _computeReads);
        int index = RecordPass(signature);
        if (RenderTrace.Enabled)
        {
            RenderTrace.Write("compute pass " + index + " name=" + signature.NameId + " writes=" +
                signature.Attachments.Length + " reads=" + signature.Reads.Length + " " + signature.Width + "x" +
                signature.Height + " plan=" + (PrefixMatchesPlan ? "match" : "conservative"));
        }
        return index;
    }

    private PassSignature GetScratchSignature(List<PassSignature?> scratch)
    {
        // The frame owns the row until EndFrame. FramePlan.Build clones rows it retains.
        int index = _frame.Count;
        if (index >= SignatureScratchLimit) return new PassSignature();
        while (scratch.Count <= index) scratch.Add(null);
        return scratch[index] ??= new PassSignature();
    }

    private int RecordPass(PassSignature signature)
    {
        int index = _frame.Count;
        for (int k = 0; k < _plans.Length; k++)
        {
            FramePlan? plan = _plans[k];
            _prefixMatches[k] = _prefixMatches[k] && plan != null &&
                                plan.MatchesPass(index, signature);
        }
        _frame.Add(signature);
        return index;
    }

    public void NoteDispatch()
    {
        Dispatches++;
        VulkanStats.NoteDispatch();
    }

    /// <summary>
    /// The load op for attachment <paramref name="attachment" /> of pass
    /// <paramref name="pass" /> when no clear was promoted into it: the plan's op
    /// while the frame so far matches the plan, LOAD otherwise.
    /// </summary>
    public AttachmentLoadOp PlannedLoad(int pass, int attachment)
    {
        FramePlan? plan = _prefixMatches[0] ? _plans[0] : _prefixMatches[1] ? _plans[1] : null;
        if (plan == null || pass < 0 || pass >= plan.PassCount) return AttachmentLoadOp.Load;
        AttachmentLoadOp op = plan.LoadOp(pass, attachment);
        if (op == AttachmentLoadOp.DontCare) PlannedDontCareLoads++;
        return op;
    }

    /// <summary>A scope reopened inside a pass that had already opened one.</summary>
    public void NoteSplit(bool allowed)
    {
        Splits++;
        if (!allowed) UndeclaredSplits++;
        VulkanStats.NotePassSplit();
    }

    public void NoteInPassClear()
    {
        InPassClears++;
        VulkanStats.NoteInPassClear();
    }

    /// <summary>
    /// Ends the frame: a hit when every pass matched the plan the frame was recorded
    /// against. Reuses a matching plan or solves a new one when the frame changed.
    /// </summary>
    public void EndFrame()
    {
        if (_frame.Count > 0)
        {
            int match = -1;
            for (int i = 0; i < _plans.Length; i++)
            {
                FramePlan? plan = _plans[i];
                if (plan != null && plan.Matches(_frame))
                {
                    match = i;
                    break;
                }
            }
            if (match >= 0)
            {
                PlanHits++;
                VulkanStats.NotePlanHit();
                // Keep both recurring frame shapes (e.g. alternating TAA history).
                // A matching immutable plan needs no new snapshots or load-op solve.
                if (match == 1) (_plans[0], _plans[1]) = (_plans[1], _plans[0]);
            }
            else
            {
                PlanMisses++;
                VulkanStats.NotePlanMiss();
                _plans[1] = _plans[0];
                _plans[0] = FramePlan.Build(_frame);
            }
        }
        _frame.Clear();
        _prefixMatches[0] = true;
        _prefixMatches[1] = true;
    }

    // ------------------------------------------------------------ clear promotion

    /// <summary>Whether deferred image clears remain to be promoted or recorded.</summary>
    public bool HasPendingClears => _pending.Count > 0;

    public void PromoteColorClear(VulkanTexture texture, uint layer, float r, float g, float b, float a, uint mipLevel = 0)
    {
        Replace(new PendingClear(texture, layer, false, r, g, b, a, mipLevel));
    }

    public void PromoteDepthClear(VulkanTexture texture, float depth, uint layer = 0, uint mipLevel = 0)
    {
        Replace(new PendingClear(texture, layer, true, depth, 0, 0, 0, mipLevel));
    }

    private void Replace(PendingClear clear)
    {
        for (int i = 0; i < _pending.Count; i++)
        {
            PendingClear existing = _pending[i];
            if (ReferenceEquals(existing.Texture, clear.Texture) && existing.Layer == clear.Layer &&
                existing.Depth == clear.Depth && existing.MipLevel == clear.MipLevel)
            {
                _pending[i] = clear;
                return;
            }
        }
        _pending.Add(clear);
    }

    public bool HasPendingClear(VulkanTexture texture)
    {
        for (int i = 0; i < _pending.Count; i++)
        {
            if (ReferenceEquals(_pending[i].Texture, texture)) return true;
        }
        return false;
    }

    /// <summary>Takes the clear of one attachment view into a load op, if one is pending.</summary>
    public bool TakeForLoad(VulkanTexture texture, uint layer, bool depth, out PendingClear clear, uint mipLevel = 0)
    {
        for (int i = 0; i < _pending.Count; i++)
        {
            PendingClear candidate = _pending[i];
            if (!ReferenceEquals(candidate.Texture, texture) || candidate.Depth != depth) continue;
            if (candidate.Layer != layer || candidate.MipLevel != mipLevel) continue;
            _pending.RemoveAt(i);
            clear = candidate;
            PromotedClears++;
            VulkanStats.NotePromotedClear();
            return true;
        }
        clear = default;
        return false;
    }

    /// <summary>Takes every clear pending on <paramref name="texture" /> (null: on every texture) for standalone commands.</summary>
    public void TakeStandalone(VulkanTexture? texture, List<PendingClear> output)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (texture != null && !ReferenceEquals(_pending[i].Texture, texture)) continue;
            output.Add(_pending[i]);
            _pending.RemoveAt(i);
        }
        // Oldest first, so two clears never reorder.
        output.Reverse();
    }

    public void NoteStandaloneClear()
    {
        StandaloneClears++;
        VulkanStats.NoteStandaloneClear();
    }

    /// <summary>A deleted texture's clears are moot.</summary>
    public void Drop(VulkanTexture texture)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_pending[i].Texture, texture)) _pending.RemoveAt(i);
        }
    }
}
