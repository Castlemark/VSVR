using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using VulkanStory.Render.Vulkan.Graph;
using Silk.NET.Vulkan;

namespace VulkanStory.Render.Vulkan.Core;

/// <summary>One attachment slot of a framebuffer.</summary>
internal struct AttachmentSlot
{
    public int TextureId;
    public uint Layer;
    public uint MipLevel;

    public readonly bool IsBound => TextureId > 0;
}

/// <summary>
/// A render target: colour attachments in GL's positional slots, an optional
/// depth attachment, and the draw-buffer mask.
/// </summary>
internal sealed class VulkanFramebuffer
{
    public int Id;
    internal (string Role, uint Width, uint Height)? XrEyeSpace;
    public uint Width;
    public uint Height;

    public AttachmentSlot[] Color = new AttachmentSlot[RenderLimits.MaxColorAttachments];
    // Physical attachment slots stay stable for attachment queries/readback.
    // Only dynamic-rendering output slots follow glDrawBuffers' routing.
    public int[]? ColorRoutes;
    public AttachmentSlot DrawColor(int output)
    {
        int attachment = ColorRoutes is null ? output : ColorRoutes[output];
        return attachment >= 0 && attachment < Color.Length ? Color[attachment] : default;
    }
    public int DepthTextureId;
    public uint DepthLayer;
    internal uint ViewMask;
    internal bool ClearViews;
    public uint DepthMipLevel;
    public AttachmentSlot Stencil;

    /// <summary>Cached interned id of the attachment formats, or -1 when stale.</summary>
    public int FormatsId = -1;
    public bool LinearColorAttachments;

    // Keep both the full and feedback-split format tuples across consecutive draws.
    internal RenderTargetFormats? RecentDeclaredFormats;
    internal RenderTargetFormats? PreviousDeclaredFormats;

    /// <summary>
    /// Bound colour slots the declared frame-graph pass leaves out of its scope (the
    /// final composition writes Primary 0 and samples Primary 1). Cleared when the pass ends.
    /// </summary>
    public uint PassExclusion;
}

/// <summary>
/// Owns framebuffers and drives dynamic rendering scopes.
///
/// The subtle part is <c>glDrawBuffers</c>. Since Phase 2 (contract C4) it is a
/// write mask, never a scope restart: the scope carries every bound colour slot,
/// and a cleared draw-buffer bit only zeroes that attachment's effective write
/// mask (dynamic enable, dynamic mask or pipeline key, per
/// <see cref="ColorWriteTier" />). The TAA motion windows toggle the motion
/// attachment that way inside one scope.
///
/// The exception is a read: the final composition pass renders into the primary
/// framebuffer's attachment 0 while sampling its attachment 1, which Vulkan only
/// allows with attachment 1 out of the scope. A draw that samples a bound slot
/// whose draw buffer is off therefore leaves that slot out (a null attachment,
/// keeping fragment output N aimed at slot N) until its draw buffer is selected
/// again or the framebuffer is rebound; those restarts are feedback splits.
/// </summary>
internal sealed unsafe class RenderTargetManager : IDisposable
{
    private readonly VulkanContext _context;
    private readonly TextureManager _textures;
    private readonly Interner<RenderTargetFormats> _formats = new();

    /// <summary>Every attachment of a scope moves in one barrier command before vkCmdBeginRendering.</summary>
    private readonly BarrierBatcher _barriers;

    private readonly List<VulkanFramebuffer?> _framebuffers = new();
    private readonly Stack<int> _freeIds = new();

    private VulkanFramebuffer? _bound;
    private bool _renderingActive;
    private bool _disposed;

    /// <summary>How many rendering scopes have been opened, for diagnostics.</summary>
    public long ScopesOpened { get; private set; }

    /// <summary>
    /// Restarts that reopened exactly the attachment set they closed (views and
    /// layouts). Draw-buffer and colour-mask changes never restart, so this stays 0.
    /// </summary>
    public long MaskRestarts { get; private set; }

    /// <summary>Restarts that left a sampled, draw-buffer-excluded slot out of the scope or let it rejoin.</summary>
    public long FeedbackSplits { get; private set; }

    // What the open scope was begun with, to recognise a restart that changed nothing.
    // Scratch is used only while preparing a scope; pass signatures own their snapshots.
    private readonly VulkanTexture?[] _scopeColour = new VulkanTexture?[RenderLimits.MaxColorAttachments];
    private readonly ImageView[] _openViews = new ImageView[RenderLimits.MaxColorAttachments];
    private int _openCount = -1;
    private ImageView _openDepthView;
    private ImageLayout _openDepthLayout;

    /// <summary>
    /// Runs right after <c>vkCmdBeginRendering</c>, inside the new scope. The
    /// occlusion query ring resumes a query the previous scope's end suspended:
    /// GL counts samples across framebuffer changes, Vulkan only within a scope.
    /// </summary>
    public Action<CommandBuffer>? ScopeOpened;
    internal Action? InvalidateMultiviewState;
    private bool multiviewActive;

    /// <summary>Runs right before <c>vkCmdEndRendering</c>, still inside the scope (ends a running query).</summary>
    public Action<CommandBuffer>? ScopeClosing;

    /// <summary>Runs right after <c>vkCmdEndRendering</c>, outside any scope (where a query pool may be reset).</summary>
    public Action<CommandBuffer>? ScopeClosed;

    /// <summary>The frame graph: declared passes, the plan and promoted clears (Phase 2 step 2).</summary>
    private readonly FrameGraph _graph;

    /// <summary>Opens the one scope of each pass on the frame-graph path.</summary>
    private readonly PassRecorder _recorder;

    public RenderTargetManager(VulkanContext context, TextureManager textures, FrameGraph? graph = null)
    {
        _context = context;
        _textures = textures;
        _barriers = textures.CreateBatcher();
        _graph = graph ?? new FrameGraph { Enabled = false };
        _recorder = new PassRecorder(context, textures, _barriers, _graph);

        // Index 0 is the default framebuffer, installed separately.
        _framebuffers.Add(null);
    }

    public VulkanFramebuffer? Bound => _bound;

    public FrameGraph Graph => _graph;

    /// <summary>The declared pass, while one is current (frame-graph path only).</summary>
    public PassDeclaration? DeclaredPass => _recorder.Declared;
    public bool RenderingActive => _renderingActive;

    public VulkanFramebuffer? Get(int id) =>
        id > 0 && id < _framebuffers.Count ? _framebuffers[id] : null;

    public int Create(uint width, uint height)
    {
        var framebuffer = new VulkanFramebuffer { Width = width, Height = height };

        if (_freeIds.Count > 0)
        {
            int reused = _freeIds.Pop();
            framebuffer.Id = reused;
            _framebuffers[reused] = framebuffer;
            return reused;
        }

        _framebuffers.Add(framebuffer);
        framebuffer.Id = _framebuffers.Count - 1;
        return framebuffer.Id;
    }

    public void Attach(int framebufferId, int attachmentIndex, int textureId, uint layer = 0, uint mipLevel = 0)
    {
        VulkanFramebuffer? framebuffer = Get(framebufferId);
        if (framebuffer == null) return;

        if (attachmentIndex == -2)
        {
            AttachmentSlot previous = framebuffer.Stencil;
            if (previous.TextureId == textureId && previous.Layer == layer && previous.MipLevel == mipLevel) return;
            framebuffer.Stencil = new AttachmentSlot { TextureId = textureId, Layer = layer, MipLevel = mipLevel };
        }
        else if (attachmentIndex < 0)
        {
            if (framebuffer.DepthTextureId == textureId && framebuffer.DepthLayer == layer && framebuffer.DepthMipLevel == mipLevel) return;
            framebuffer.DepthTextureId = textureId;
            framebuffer.DepthLayer = layer;
            framebuffer.DepthMipLevel = mipLevel;
        }
        else if (attachmentIndex < RenderLimits.MaxColorAttachments)
        {
            AttachmentSlot previous = framebuffer.Color[attachmentIndex];
            if (previous.TextureId == textureId && previous.Layer == layer && previous.MipLevel == mipLevel) return;
            framebuffer.Color[attachmentIndex] = new AttachmentSlot { TextureId = textureId, Layer = layer, MipLevel = mipLevel };
        }

        framebuffer.FormatsId = -1;

        // GL attaches to the bound framebuffer, so an open scope no longer
        // describes the target: the next draw must reopen on the new views.
        if (_bound == framebuffer) _needsRestart = true;
    }

    public void SetColorRoutes(int framebufferId, int[]? routes)
    {
        VulkanFramebuffer? framebuffer = Get(framebufferId);
        if (framebuffer is null) return;
        if (routes is null ? framebuffer.ColorRoutes is null : framebuffer.ColorRoutes is not null && routes.AsSpan().SequenceEqual(framebuffer.ColorRoutes)) return;
        framebuffer.ColorRoutes = routes is null ? null : (int[])routes.Clone();
        framebuffer.FormatsId = -1;
        framebuffer.PassExclusion = 0;
        if (_bound == framebuffer) _needsRestart = true;
    }

    internal int[] InvalidateTexture(int texture)
    {
        var changed = new List<int>();
        foreach (VulkanFramebuffer? framebuffer in _framebuffers)
        {
            if (framebuffer is null || framebuffer.DepthTextureId != texture && framebuffer.Stencil.TextureId != texture && !framebuffer.Color.Any(slot => slot.TextureId == texture)) continue;
            framebuffer.FormatsId = -1;
            if (ReferenceEquals(_bound, framebuffer)) _needsRestart = true;
            changed.Add(framebuffer.Id);
        }
        return changed.ToArray();
    }

    private void NoteFeedbackSplit()
    {
        FeedbackSplits++;
        VulkanStats.NoteFeedbackSplit();
    }

    /// <summary>Whether colour slot <paramref name="index" /> is part of the scope the framebuffer opens.</summary>
    private static bool InScope(VulkanFramebuffer framebuffer, int index) =>
        framebuffer.DrawColor(index).IsBound && ((framebuffer.PassExclusion >> index) & 1) == 0;

    private bool _needsRestart;

    /// <summary>
    /// Whether the scope holds its depth attachment in the read-only layout.
    ///
    /// GL lets a pass sample the depth buffer it is drawing against as long as
    /// depth writes are off - the liquid pass reads scene depth that way to fade
    /// water at its edges. Attachment and descriptor share a read-only depth layout; stencil
    /// remains writable when its fixed-function operations need it.
    /// </summary>
    public bool DepthReadOnly { get; private set; }
    public bool StencilWritable { get; private set; }
    internal ImageLayout DepthSamplingLayout => StencilWritable ? ImageLayout.DepthReadOnlyStencilAttachmentOptimal : ImageLayout.DepthStencilReadOnlyOptimal;
    private ImageLayout DepthAttachmentLayout => DepthReadOnly ? DepthSamplingLayout : ImageLayout.DepthStencilAttachmentOptimal;
    private ResourceUsage DepthUsage => !DepthReadOnly ? ResourceUsage.DepthWrite : StencilWritable ? ResourceUsage.DepthReadStencilWriteSampled : ResourceUsage.DepthReadOnlySampled;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void SetDepthReadOnly(bool readOnly, bool stencilWritable = false)
    {
        stencilWritable &= readOnly;
        if (DepthReadOnly == readOnly && StencilWritable == stencilWritable) return;
        DepthReadOnly = readOnly;
        StencilWritable = stencilWritable;
        if (_renderingActive) _needsRestart = true;
    }

    /// <summary>Whether a texture is the bound framebuffer's depth attachment.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool IsBoundDepth(int textureId) =>
        _bound != null && textureId > 0 && _bound.DepthTextureId == textureId;

    /// <summary>
    /// Whether a texture takes part in the rendering scope the bound framebuffer
    /// is about to open, and so has to keep its attachment layout.
    ///
    /// Only slots the draw actually writes count. A colour attachment masked out
    /// of glDrawBuffers is not part of the scope at all, and the composition pass
    /// samples exactly such a slot - so it has to stay transitionable, or it is
    /// read in the colour-attachment layout it was left in.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool IsAttachmentOfBound(int textureId)
    {
        if (_bound == null || textureId <= 0) return false;
        if (_bound.DepthTextureId == textureId) return true;
        if (_bound.Stencil.TextureId == textureId) return true;

        for (int i = 0; i < _bound.Color.Length; i++)
        {
            if (_bound.DrawColor(i).TextureId != textureId) continue;
            // Left out of the declared pass's scope: sampled directly, not feedback.
            if (((_bound.PassExclusion >> i) & 1) != 0) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Binds a framebuffer. Nothing is recorded here: GL lets a bind be followed
    /// by more state changes before anything is drawn, so the scope opens lazily
    /// at the first draw or clear.
    /// </summary>
    public void Bind(CommandBuffer commandBuffer, int framebufferId)
    {
        VulkanFramebuffer? framebuffer = Get(framebufferId);
        if (ReferenceEquals(framebuffer, _bound)) return;

        EndRendering(commandBuffer);
        // A pass is declared on one target; binding another ends it.
        if (_recorder.Declared != null) ClearPassDeclaration();
        _bound = framebuffer;
        _needsRestart = false;
    }

    public void Delete(int framebufferId)
    {
        VulkanFramebuffer? framebuffer = Get(framebufferId);
        if (framebuffer == null) return;

        if (ReferenceEquals(framebuffer, _bound)) _bound = null;
        if (ReferenceEquals(framebuffer, _recorder.DeclaredOn)) ClearPassDeclaration();
        _framebuffers[framebufferId] = null;
        _freeIds.Push(framebufferId);
    }

    // ------------------------------------------------------------------- passes

    /// <summary>
    /// Declares a frame-graph pass on <paramref name="framebufferId" /> (0: the bound
    /// target), binding it. The pass's scope opens lazily at its first draw or in-pass
    /// clear, exactly once unless something forces a split. Re-declaring the current
    /// pass (same name, target and slots) changes nothing. With the frame graph off this
    /// only binds, so the same frame code drives both paths.
    /// </summary>
    public void DeclarePass(CommandBuffer commandBuffer, PassDeclaration declaration, int framebufferId)
    {
        VulkanFramebuffer? target = BeginDeclaration(commandBuffer, framebufferId, declaration.Name, declaration.ColorSlots);
        if (target != null) _recorder.Declare(declaration, target);
    }

    public void DeclareNativePass(CommandBuffer commandBuffer, NativePassDescription pass, int framebufferId,
        ReadOnlySpan<int> reads, int[]? retainedReads)
    {
        VulkanFramebuffer? target = BeginDeclaration(commandBuffer, framebufferId, pass.Name, pass.ColorSlots);
        if (target != null) _recorder.DeclareNative(pass, target, reads, retainedReads);
    }

    private VulkanFramebuffer? BeginDeclaration(CommandBuffer commandBuffer, int framebufferId, string name, uint colorSlots)
    {
        if (!_graph.Enabled)
        {
            // No pass bookkeeping, but the scope still holds only the declared slots.
            if (framebufferId <= 0) return null;
            Bind(commandBuffer, framebufferId);
            ApplyPassExclusion(commandBuffer, _bound!, colorSlots);
            return null;
        }

        VulkanFramebuffer? target = framebufferId > 0 ? Get(framebufferId) : _bound;
        if (target == null)
        {
            EndPass(commandBuffer);
            return null;
        }

        if (IsCurrentDeclaration(target, name, colorSlots)) return null;

        EndPass(commandBuffer);
        Bind(commandBuffer, target.Id);

        ApplyPassExclusion(commandBuffer, target, colorSlots);
        return target;
    }

    private bool IsCurrentDeclaration(VulkanFramebuffer target, string name, uint colorSlots)
    {
        PassDeclaration? current = _recorder.Declared;
        return current != null && ReferenceEquals(_recorder.DeclaredOn, target) && ReferenceEquals(_bound, target) &&
            current.Name == name && current.ColorSlots == colorSlots;
    }

    /// <summary>
    /// A new pass is a new use of the target: every bound slot is in its scope except the slots
    /// the pass leaves out, which can then be sampled. A change reopens an open scope.
    /// </summary>
    private void ApplyPassExclusion(CommandBuffer commandBuffer, VulkanFramebuffer target, uint colorSlots)
    {
        uint exclusion = 0;
        for (int i = 0; i < target.Color.Length; i++)
        {
            if (target.DrawColor(i).IsBound && ((colorSlots >> i) & 1) == 0) exclusion |= 1u << i;
        }
        if (target.PassExclusion == exclusion) return;
        target.PassExclusion = exclusion;
        target.FormatsId = -1;
        if (ReferenceEquals(target, _bound) && _renderingActive) EndRendering(commandBuffer);
    }

    /// <summary>Ends the current pass, declared or not: closes its scope. No-op with the frame graph off.</summary>
    public void EndPass(CommandBuffer commandBuffer)
    {
        if (!_graph.Enabled) return;
        EndRendering(commandBuffer);
        ClearPassDeclaration();
    }

    private void ClearPassDeclaration()
    {
        VulkanFramebuffer? target = _recorder.DeclaredOn;
        if (target != null && target.PassExclusion != 0)
        {
            target.PassExclusion = 0;
            target.FormatsId = -1;
            if (ReferenceEquals(target, _bound) && _renderingActive) _needsRestart = true;
        }
        _recorder.ClearDeclaration();
    }

    /// <summary>
    /// Records the clears promoted into <paramref name="texture" /> as clear-image commands,
    /// closing an open scope first: the texture is about to be used some other way (sampled,
    /// copied, read back, uploaded to) before any pass attached it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void FlushPendingClears(CommandBuffer commandBuffer, VulkanTexture texture)
    {
        if (!_graph.HasPendingClears || !_graph.HasPendingClear(texture)) return;
        EndRendering(commandBuffer);
        _recorder.FlushClears(commandBuffer, texture);
    }

    /// <summary>Every clear still pending at the end of the frame lands as a clear-image command.</summary>
    public void FlushAllPendingClears(CommandBuffer commandBuffer)
    {
        if (!_graph.HasPendingClears) return;
        EndRendering(commandBuffer);
        _recorder.FlushClears(commandBuffer, null);
    }

    /// <summary>A deleted texture's pending clears are dropped.</summary>
    public void DropPendingClears(VulkanTexture texture) => _graph.Drop(texture);

    // ------------------------------------------------------------------- scopes

    /// <summary>
    /// Opens a rendering scope if one is not already open, transitioning every
    /// participating attachment into its attachment layout. Every bound colour
    /// slot participates unless the declared pass leaves it out; a pass that samples
    /// such a slot moves it to a shader-readable layout itself.
    /// </summary>
    internal void SetColorInterpretation(CommandBuffer commandBuffer, VulkanFramebuffer framebuffer, bool linearColor)
    {
        if (linearColor)
        {
            bool hasSrgb = false;
            foreach (AttachmentSlot slot in framebuffer.Color)
                if (_textures.Get(slot.TextureId) is { } image && VulkanTexture.LinearColorFormat(image.Format) != image.Format) { hasSrgb = true; break; }
            linearColor = hasSrgb;
        }
        if (framebuffer.LinearColorAttachments == linearColor) return;
        // Pending load clears belong to the old interpretation. Finish them
        // before changing views or the interned pipeline formats.
        FlushAllPendingClears(commandBuffer);
        EndRendering(commandBuffer);
        framebuffer.LinearColorAttachments = linearColor;
        framebuffer.FormatsId = -1;
    }

    internal Func<CommandBuffer, VulkanFramebuffer, ImageView>? ResolveXrShadingRate;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void EnsureRendering(CommandBuffer commandBuffer)
    {
        if (_renderingActive && !_needsRestart) return;
        if (_bound == null) return;

        bool restarting = _renderingActive;
        if (_renderingActive) EndRendering(commandBuffer);

        VulkanFramebuffer framebuffer = _bound;
        ImageView shadingRateView = framebuffer.XrEyeSpace != null && ResolveXrShadingRate != null &&
            SamplesOf(framebuffer) == SampleCountFlags.Count1Bit
            ? ResolveXrShadingRate(commandBuffer, framebuffer) : default;
        int highest = HighestScopeAttachment(framebuffer);
        int count = highest + 1;
        bool graph = _graph.Enabled;

        Span<RenderingAttachmentInfo> attachments = stackalloc RenderingAttachmentInfo[count];
        // Frame-graph path: the pass recorder queues the barriers and picks the load ops.
        Span<VulkanTexture?> scopeColour = _scopeColour.AsSpan(0, count);
        scopeColour.Clear();
        VulkanTexture? scopeDepth = null;

        for (int i = 0; i < count; i++)
        {
            AttachmentSlot slot = framebuffer.DrawColor(i);

            if (!InScope(framebuffer, i))
            {
                // A null view keeps fragment output i pointed at slot i: an
                // unbound slot, or one the declared pass leaves out.
                attachments[i] = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = default,
                    ImageLayout = ImageLayout.Undefined,
                    LoadOp = AttachmentLoadOp.DontCare,
                    StoreOp = AttachmentStoreOp.DontCare,
                };
                continue;
            }

            VulkanTexture? texture = _textures.Get(slot.TextureId);
            if (texture == null)
            {
                attachments[i] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo };
                continue;
            }

            // Blend state can change inside the scope, so the attachment is
            // declared for the widest colour use (read and write).
            if (graph) scopeColour[i] = texture;
            else _textures.Require(_barriers, commandBuffer, texture, ResourceUsage.ColorBlend);

            attachments[i] = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                // The slot's layer, not the whole image: an array attached once
                // per layer must reach a different layer each time.
                ImageView = framebuffer.ViewMask != 0 ? texture.View :
                    texture.ViewOfLayer(slot.Layer, slot.MipLevel, framebuffer.LinearColorAttachments),
                ImageLayout = ImageLayout.ColorAttachmentOptimal,
                // LOAD preserves what is already there, which is GL's model: a
                // framebuffer keeps its contents until something clears it.
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
            };
        }

        RenderingAttachmentInfo depthAttachment = default;
        bool hasDepth = false;
        if (framebuffer.DepthTextureId > 0)
        {
            VulkanTexture? depth = _textures.Get(framebuffer.DepthTextureId);
            if (depth != null)
            {
                ImageLayout depthLayout = DepthAttachmentLayout;
                // Read-only depth may be sampled by the draws of this scope.
                if (graph) scopeDepth = depth;
                else _textures.Require(_barriers, commandBuffer, depth,
                    DepthUsage);
                depthAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = framebuffer.ViewMask != 0 ? depth.View :
                        depth.ViewOfLayer(framebuffer.DepthLayer, framebuffer.DepthMipLevel),
                    ImageLayout = depthLayout,
                    LoadOp = AttachmentLoadOp.Load,
                    StoreOp = AttachmentStoreOp.Store,
                };
                hasDepth = true;
            }
        }

        RenderingAttachmentInfo stencilAttachment = default;
        bool hasStencil = false;
        if (framebuffer.Stencil.TextureId > 0 && _textures.Get(framebuffer.Stencil.TextureId) is { } stencil)
        {
            stencilAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = stencil.ViewOfLayer(framebuffer.Stencil.Layer, framebuffer.Stencil.MipLevel),
                ImageLayout = DepthAttachmentLayout,
                LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store,
            };
            hasStencil = true;
            if (!hasDepth)
            {
                if (graph) scopeDepth = stencil;
                else _textures.Require(_barriers, commandBuffer, stencil, DepthUsage);
                depthAttachment = stencilAttachment; // The recorder tracks the one depth/stencil image.
            }
        }

        if (graph)
        {
            _recorder.Prepare(commandBuffer, framebuffer, scopeColour, scopeDepth, DepthReadOnly,
                FormatsIdOf(framebuffer), _framebuffers, attachments, ref depthAttachment, StencilWritable);
            scopeColour.Clear();
        }

        _barriers.Flush(commandBuffer);

        if (framebuffer.ClearViews)
        {
            depthAttachment.LoadOp = AttachmentLoadOp.Clear;
            depthAttachment.ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1, 0) };
            framebuffer.ClearViews = false;
        }
        fixed (RenderingAttachmentInfo* attachmentsPtr = attachments)
        {
            var shadingRate = new RenderingFragmentShadingRateAttachmentInfoKHR
            {
                SType = StructureType.RenderingFragmentShadingRateAttachmentInfoKhr,
                ImageView = shadingRateView,
                ImageLayout = ImageLayout.FragmentShadingRateAttachmentOptimalKhr,
                ShadingRateAttachmentTexelSize = _context.XrShadingRateTile,
            };
            var rendering = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                ViewMask = framebuffer.ViewMask,
                PNext = shadingRateView.Handle != 0 ? &shadingRate : null,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(framebuffer.Width, framebuffer.Height)),
                LayerCount = 1,
                ColorAttachmentCount = (uint)attachments.Length,
                PColorAttachments = attachments.Length == 0 ? null : attachmentsPtr,
                PDepthAttachment = hasDepth ? &depthAttachment : null,
                PStencilAttachment = hasStencil ? &stencilAttachment : null,
            };

            _context.Api.CmdBeginRendering(commandBuffer, &rendering);
        }

        // A restart that reopened the very set it closed bought nothing: with
        // write masks carrying draw buffers and motion windows this never happens.
        ImageView depthView = hasDepth ? depthAttachment.ImageView : default;
        ImageLayout depthLayoutOpened = hasDepth ? depthAttachment.ImageLayout : ImageLayout.Undefined;
        bool unchanged = restarting && count == _openCount && depthView.Handle == _openDepthView.Handle
            && depthLayoutOpened == _openDepthLayout;
        for (int i = 0; unchanged && i < count; i++)
        {
            unchanged = attachments[i].ImageView.Handle == _openViews[i].Handle;
        }
        if (unchanged)
        {
            MaskRestarts++;
            VulkanStats.NoteMaskRestart();
        }
        _openCount = count;
        _openDepthView = depthView;
        _openDepthLayout = depthLayoutOpened;
        for (int i = 0; i < count; i++) _openViews[i] = attachments[i].ImageView;

        _renderingActive = true;
        multiviewActive = framebuffer.ViewMask != 0;
        if (multiviewActive) InvalidateMultiviewState?.Invoke();
        _needsRestart = false;
        ScopesOpened++;
        VulkanStats.NoteScopeOpened();
        ScopeOpened?.Invoke(commandBuffer);
    }

    /// <summary>
    /// Closes the scope. Uploads and layout transitions have to happen outside
    /// one, so this is called before them and the scope reopens on the next draw.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void EndRendering(CommandBuffer commandBuffer)
    {
        if (!_renderingActive) return;
        ScopeClosing?.Invoke(commandBuffer);
        _context.Api.CmdEndRendering(commandBuffer);
        if (multiviewActive) InvalidateMultiviewState?.Invoke();
        _renderingActive = false;
        ScopeClosed?.Invoke(commandBuffer);
    }

    // ------------------------------------------------------------------- clears

    /// <summary>
    /// Clears one colour slot of a declared native pass (docs/vulkan.md,
    /// decision 4). Unlike <see cref="ClearColor" /> this consults no draw-buffer mask and no
    /// tracked colour mask - a native pass states the slots it writes, and a slot it states is a
    /// slot it may clear. With the frame graph on and no scope open yet the clear is promoted, so
    /// it becomes the scope's load op instead of a second write.
    /// </summary>
    public void ClearPassAttachment(CommandBuffer commandBuffer, int attachment, float r, float g, float b, float a)
    {
        if (_bound == null) return;
        if ((uint)attachment >= (uint)_bound.Color.Length) return;
        if (!_bound.DrawColor(attachment).IsBound) return;

        // Deferred transfer clears carry the image's base format. Linear-view
        // clears stay in rendering so both load/clear operations use that view.
        if (_graph.Enabled && !_bound.LinearColorAttachments && (!_renderingActive || _needsRestart))
        {
            VulkanTexture? texture = _textures.Get(_bound.DrawColor(attachment).TextureId);
            if (texture == null) return;
            EndRendering(commandBuffer);
            _graph.PromoteColorClear(texture, _bound.DrawColor(attachment).Layer, r, g, b, a, _bound.DrawColor(attachment).MipLevel);
            return;
        }

        EnsureRendering(commandBuffer);
        if (!_renderingActive) return;
        if (_graph.Enabled) _graph.NoteInPassClear();

        var clear = new ClearAttachment
        {
            AspectMask = ImageAspectFlags.ColorBit,
            ColorAttachment = (uint)attachment,
            ClearValue = new ClearValue(new ClearColorValue(r, g, b, a)),
        };
        var rect = new ClearRect
        {
            Rect = new Rect2D(new Offset2D(0, 0), new Extent2D(_bound.Width, _bound.Height)),
            BaseArrayLayer = 0,
            LayerCount = 1,
        };
        _context.Api.CmdClearAttachments(commandBuffer, 1, &clear, 1, &rect);
    }

    /// <summary>
    /// A colour clear of the bound target. The caller has applied the draw buffers and colour mask
    /// the client stated (VulkanClientPlatform.ClearTargetColor): glClearBuffer on a draw buffer
    /// glDrawBuffers left out, or through an all-false glColorMask, never reaches here.
    /// </summary>
    public void ClearColor(CommandBuffer commandBuffer, int attachment, float r, float g, float b, float a)
    {
        if (_bound == null) return;

        // glClearBuffer names a draw buffer, and one that glDrawBuffers left out
        // is simply not cleared - the game clears attachments 2 and 3 of the
        // primary target while only 0 and 1 are selected. Nor does GL clear
        // through an all-false glColorMask. A clear on an attachment whose
        // effective write mask is zero is a no-op on every path: GL keeps an attachment the
        // shader never writes, and Vulkan would write garbage into it. Both rules are the
        // platform's now, applied to the draw buffers and mask it stated before calling here.
        if ((uint)attachment >= (uint)_bound.Color.Length) return;
        if (!_bound.DrawColor(attachment).IsBound) return;

        if (_graph.Enabled && !ClearColorOnGraph(commandBuffer, attachment, r, g, b, a)) return;
        if (!_graph.Enabled && !InScope(_bound, attachment))
        {
            // Left out of the declared pass: GL still clears the texture, outside any scope.
            ClearImage(commandBuffer, _bound.DrawColor(attachment), r, g, b, a);
            return;
        }
        if (!_graph.Enabled) EnsureRendering(commandBuffer);
        if (!_renderingActive) return;

        var clear = new ClearAttachment
        {
            AspectMask = ImageAspectFlags.ColorBit,
            ColorAttachment = (uint)attachment,
            ClearValue = new ClearValue(new ClearColorValue(r, g, b, a)),
        };
        var rect = new ClearRect
        {
            Rect = new Rect2D(new Offset2D(0, 0), new Extent2D(_bound.Width, _bound.Height)),
            BaseArrayLayer = 0,
            LayerCount = 1,
        };
        _context.Api.CmdClearAttachments(commandBuffer, 1, &clear, 1, &rect);
    }

    private void ClearImage(CommandBuffer commandBuffer, AttachmentSlot slot, float r, float g, float b, float a)
    {
        VulkanTexture? texture = _textures.Get(slot.TextureId);
        if (texture == null) return;
        EndRendering(commandBuffer);
        _textures.Require(_barriers, commandBuffer, texture, ResourceUsage.TransferDst);
        _barriers.Flush(commandBuffer);
        var value = new ClearColorValue(r, g, b, a);
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, slot.MipLevel, 1, slot.Layer, 1);
        _context.Api.CmdClearColorImage(commandBuffer, texture.Image, ImageLayout.TransferDstOptimal, &value, 1, &range);
    }

    /// <summary>
    /// The frame-graph half of a colour clear. A slot left out by the declared pass is not in
    /// the scope, but its draw buffer is on, so its texture is cleared through a promoted clear.
    /// Inside an open pass the clear stays vkCmdClearAttachments and is counted (returns
    /// true with the scope open). With no pass open a full-mask clear is promoted into the
    /// next scope attaching the image (returns false); a partial glColorMask clear opens
    /// the scope and clears in it, as before.
    /// </summary>
    private bool ClearColorOnGraph(CommandBuffer commandBuffer, int attachment, float r, float g, float b, float a)
    {
        VulkanFramebuffer target = _bound!;
        if (!InScope(target, attachment))
        {
            // Left out by the declared pass while its draw buffer is on: GL clears the
            // texture, so the clear is promoted and lands before the texture's next use.
            if (((target.PassExclusion >> attachment) & 1) != 0)
            {
                VulkanTexture? excluded = _textures.Get(target.DrawColor(attachment).TextureId);
                if (excluded != null)
                {
                    _graph.PromoteColorClear(excluded, target.DrawColor(attachment).Layer, r, g, b, a, target.DrawColor(attachment).MipLevel);
                }
            }
            return false;
        }

        if (!_renderingActive || _needsRestart)
        {
            VulkanTexture? texture = _textures.Get(target.DrawColor(attachment).TextureId);
            if (texture == null) return false;
            EndRendering(commandBuffer);
            _graph.PromoteColorClear(texture, target.DrawColor(attachment).Layer, r, g, b, a, target.DrawColor(attachment).MipLevel);
            return false;
        }

        _graph.NoteInPassClear();
        return true;
    }

    public void ClearDepth(CommandBuffer commandBuffer, float depth)
    {
        if (_bound == null || _bound.DepthTextureId <= 0) return;

        if (_graph.Enabled)
        {
            VulkanTexture? texture = _textures.Get(_bound.DepthTextureId);
            if (texture == null) return;
            if (!_renderingActive || _needsRestart || DepthReadOnly)
            {
                // No pass open (or the scope is about to change): LOAD_OP_CLEAR on the next scope.
                EndRendering(commandBuffer);
                SetDepthReadOnly(false);
                _graph.PromoteDepthClear(texture, depth, _bound.DepthLayer, _bound.DepthMipLevel);
                return;
            }
            _graph.NoteInPassClear();
        }

        // A read-only depth attachment cannot be cleared; a clear is a write.
        SetDepthReadOnly(false);
        if (!_graph.Enabled) EnsureRendering(commandBuffer);
        if (!_renderingActive) return;

        var clear = new ClearAttachment
        {
            AspectMask = ImageAspectFlags.DepthBit,
            ClearValue = new ClearValue(depthStencil: new ClearDepthStencilValue(depth, 0)),
        };
        var rect = new ClearRect
        {
            Rect = new Rect2D(new Offset2D(0, 0), new Extent2D(_bound.Width, _bound.Height)),
            BaseArrayLayer = 0,
            LayerCount = 1,
        };
        _context.Api.CmdClearAttachments(commandBuffer, 1, &clear, 1, &rect);
    }

    // ------------------------------------------------------------------ formats

    /// <summary>
    /// The attachment formats of the bound target, for the pipeline key. They
    /// follow the scope, not the draw buffers, so a mask toggle keeps the id: an
    /// unbound or sample-excluded slot reports <see cref="Format.Undefined" />,
    /// agreeing with the null attachment the scope was opened with.
    /// </summary>
    public int FormatsIdOf(VulkanFramebuffer framebuffer)
    {
        if (framebuffer.FormatsId >= 0) return framebuffer.FormatsId;

        int count = HighestScopeAttachment(framebuffer) + 1;
        var colorFormats = new Format[Math.Max(count, 0)];

        for (int i = 0; i < count; i++)
        {
            AttachmentSlot slot = framebuffer.DrawColor(i);
            VulkanTexture? texture = InScope(framebuffer, i) ? _textures.Get(slot.TextureId) : null;
            Format format = texture?.Format ?? Format.Undefined;
            colorFormats[i] = framebuffer.LinearColorAttachments ? VulkanTexture.LinearColorFormat(format) : format;
        }

        Format depthFormat = Format.Undefined;
        if (framebuffer.DepthTextureId > 0)
        {
            depthFormat = _textures.Get(framebuffer.DepthTextureId)?.Format ?? Format.Undefined;
        }

        framebuffer.FormatsId = _formats.Intern(new RenderTargetFormats(colorFormats, depthFormat, StencilFormatOf(framebuffer), SamplesOf(framebuffer))
            { ViewMask = framebuffer.ViewMask });
        return framebuffer.FormatsId;
    }

    /// <summary>The formats behind an id <see cref="FormatsIdOf" /> handed out.</summary>
    public RenderTargetFormats FormatsOf(int formatsId) => _formats.Get(formatsId);

    /// <summary>
    /// Whether the attachment formats of the scope <paramref name="framebuffer" /> opens now are
    /// <paramref name="expected" />: what a native draw checks its pipeline against. The same
    /// comparison as building <see cref="DeclaredFormats" /> for the scope and calling Equals,
    /// without allocating anything per draw.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool ScopeFormatsMatch(VulkanFramebuffer framebuffer, RenderTargetFormats? expected)
    {
        if (expected is null || expected.ViewMask != framebuffer.ViewMask) return false;

        uint colorSlots = ~framebuffer.PassExclusion;
        int count = DeclaredColorCount(framebuffer, colorSlots);
        if (expected.ColorFormats.Length != count) return false;
        for (int i = 0; i < count; i++)
        {
            if (DeclaredColorFormat(framebuffer, colorSlots, i, framebuffer.LinearColorAttachments) != expected.ColorFormats[i]) return false;
        }
        return DepthFormatOf(framebuffer) == expected.DepthFormat && StencilFormatOf(framebuffer) == expected.StencilFormat && SamplesOf(framebuffer) == expected.Samples;
    }

    /// <summary>
    /// The attachment formats of the scope a pass declared with <paramref name="colorSlots" /> opens
    /// on <paramref name="framebuffer" />: every bound slot among them, whatever pass the target
    /// is in now (a native system builds its pipeline before its pass is declared).
    /// </summary>
    public RenderTargetFormats DeclaredFormats(VulkanFramebuffer framebuffer, uint colorSlots, bool linearColor = false)
    {
        int count = DeclaredColorCount(framebuffer, colorSlots);
        Span<Format> colorFormats = stackalloc Format[count];
        for (int i = 0; i < count; i++)
        {
            colorFormats[i] = DeclaredColorFormat(framebuffer, colorSlots, i, linearColor);
        }

        // Resolve live formats before comparing: routing and texture storage can change in place.
        Format depth = DepthFormatOf(framebuffer);
        Format stencil = StencilFormatOf(framebuffer);
        SampleCountFlags samples = SamplesOf(framebuffer);
        if (framebuffer.RecentDeclaredFormats is { } recent && recent.Matches(colorFormats, depth, stencil, samples))
            return recent;

        RenderTargetFormats result = framebuffer.PreviousDeclaredFormats is { } previous &&
            previous.Matches(colorFormats, depth, stencil, samples)
            ? previous
            : new RenderTargetFormats(colorFormats.ToArray(), depth, stencil, samples) { ViewMask = framebuffer.ViewMask };
        framebuffer.PreviousDeclaredFormats = framebuffer.RecentDeclaredFormats;
        framebuffer.RecentDeclaredFormats = result;
        return result;
    }

    /// <summary>Colour attachments of the scope a pass declared with <paramref name="colorSlots" /> opens (highest bound slot among them + 1).</summary>
    private static int DeclaredColorCount(VulkanFramebuffer framebuffer, uint colorSlots)
    {
        int count = 0;
        for (int i = 0; i < RenderLimits.MaxColorAttachments; i++)
        {
            if (framebuffer.DrawColor(i).IsBound && ((colorSlots >> i) & 1) != 0) count = i + 1;
        }
        return count;
    }

    /// <summary>The format of colour slot <paramref name="index" /> in that scope; Undefined for a slot it leaves out.</summary>
    private Format DeclaredColorFormat(VulkanFramebuffer framebuffer, uint colorSlots, int index, bool linearColor)
    {
        bool inScope = framebuffer.DrawColor(index).IsBound && ((colorSlots >> index) & 1) != 0;
        VulkanTexture? texture = inScope ? _textures.Get(framebuffer.DrawColor(index).TextureId) : null;
        Format format = texture?.Format ?? Format.Undefined;
        return linearColor ? VulkanTexture.LinearColorFormat(format) : format;
    }

    private Format DepthFormatOf(VulkanFramebuffer framebuffer) =>
        framebuffer.DepthTextureId > 0
            ? _textures.Get(framebuffer.DepthTextureId)?.Format ?? Format.Undefined
            : Format.Undefined;

    private Format StencilFormatOf(VulkanFramebuffer framebuffer) => _textures.Get(framebuffer.Stencil.TextureId)?.Format ?? Format.Undefined;
    private SampleCountFlags SamplesOf(VulkanFramebuffer framebuffer)
    {
        foreach (AttachmentSlot slot in framebuffer.Color)
            if (_textures.Get(slot.TextureId) is { } color) return color.Samples;
        return _textures.Get(framebuffer.DepthTextureId)?.Samples ?? _textures.Get(framebuffer.Stencil.TextureId)?.Samples ?? SampleCountFlags.Count1Bit;
    }

    /// <summary>Colour attachments of the scope the framebuffer opens (highest participating slot + 1).</summary>
    public int EnabledAttachmentCount(VulkanFramebuffer framebuffer) =>
        HighestScopeAttachment(framebuffer) + 1;

    private static int HighestScopeAttachment(VulkanFramebuffer framebuffer)
    {
        int highest = -1;
        for (int i = 0; i < RenderLimits.MaxColorAttachments; i++)
        {
            if (InScope(framebuffer, i)) highest = i;
        }
        return highest;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _framebuffers.Clear();
    }
}
