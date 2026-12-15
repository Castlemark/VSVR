using System;
using System.Collections.Generic;
using VulkanStory.Render.Vulkan.Core;
using Silk.NET.Vulkan;
using EnumBlendMode = VulkanStory.Contracts.RenderBlendMode;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;
using Graph = VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

/// <summary>
/// The fixed-function state the client stated through the platform's virtuals, with OpenGL's
/// semantics, owned by the platform (docs/vulkan.md, decision 3: a native
/// system reads client state, never the device's). The generic native draw
/// (VulkanClientPlatform.NativeStated.cs) builds its pipeline, pass and textures from this alone.
///
/// Semantics that differ from a naive record, each as the OpenGL body does it:
/// - blend: <c>glBlendFunc</c> sets every draw buffer, <c>glBlendFunci</c> one; <c>glDisable(GL_BLEND)</c>
///   keeps the functions (<see cref="SetBlendMode" />, <see cref="SetSlotBlend" />, <see cref="SetBlendEnabled" />);
/// - colour mask: <c>glColorMask</c> is global (<see cref="ColorMask" />);
/// - draw buffers: per framebuffer, and a framebuffer nobody selected for writes attachment 0 only,
///   GL's default for a framebuffer object (<see cref="DrawBuffers" />);
/// - texture units: 2D/legacy array, volume and cube bindings are retained independently;
///   the linked sampler kind selects the binding used by a draw;
/// - viewport: a framebuffer bind does not change it; the platform's own bind states the full target.
/// Stencil retains separate front/back operations and masks. Draws on targets without
/// a stencil attachment bypass the stencil test, as on GL.
/// </summary>
internal sealed class StatedRenderState
{
    public const int MaxColorAttachments = RenderLimits.MaxColorAttachments;
    public const int MaxTextureUnits = RenderLimits.MaxTextureUnits;

    private readonly AttachmentBlend[] _blend = new AttachmentBlend[MaxColorAttachments];
    internal readonly NativePipelineDescription DrawPipelineRequest = new();
    internal readonly NativePassDescription DrawPassRequest = new() { Generic = true };
    private readonly Dictionary<(int FramebufferId, int Count), AttachmentBlend[]> _blendSnapshots = new();
    private readonly Dictionary<BlendSignature, AttachmentBlend[]> _recentBlendValues = new();
    private const int BlendValueLimit = 128;
    private readonly Dictionary<int, uint> _drawBuffers = new();
    private readonly Dictionary<int, int[]> _drawBufferRoutes = new();
    internal Action<int, int[]?>? ColorRoutesChanged;
    private readonly int[] _unitTextures = new int[MaxTextureUnits];
    private readonly int[] _unitVolumes = new int[MaxTextureUnits];
    private readonly int[] _unitCubes = new int[MaxTextureUnits];
    private readonly int[] _unitSamplers = new int[MaxTextureUnits];

    public StatedRenderState()
    {
        for (int i = 0; i < _blend.Length; i++) _blend[i] = AttachmentBlend.Default;
    }

    public bool BlendEnabled => _blend[0].Enabled;
    internal int ActiveTextureUnit { get; set; }

    /// <summary>The channels <c>glColorMask</c> left writable, applied to every attachment.</summary>
    public ColorComponentFlags ColorMask => _blend[0].WriteMask;

    public bool DepthTest { get; set; }
    public bool DepthWrite { get; set; } = true;
    public CompareOp DepthCompare { get; set; } = CompareOp.Less;
    public bool CullEnabled { get; set; }
    private CullModeFlags cullFaces = CullModeFlags.BackBit;
    public bool CullBack { get => cullFaces == CullModeFlags.BackBit; set => cullFaces = value ? CullModeFlags.BackBit : CullModeFlags.FrontBit; }
    internal CullModeFlags CullFaces { get => cullFaces; set => cullFaces = value; }
    public float LineWidth { get; set; } = 1f;
    public bool Wireframe { get; set; }
    public bool ScissorEnabled { get; set; }
    public Rect2D Scissor { get; set; }
    public Rect2D Viewport { get; set; }
    public bool StencilTest { get; set; }
    internal StencilOpState StencilFront = NativePipelineDescription.DefaultStencil, StencilBack = NativePipelineDescription.DefaultStencil;
    internal System.Numerics.Vector4 BlendConstants;
    internal bool RasterizerDiscard;
    internal bool FramebufferSrgb;
    internal bool PolygonOffsetFill, PolygonOffsetLine, PolygonOffsetPoint;
    internal float PolygonOffsetFactor, PolygonOffsetUnits;

    public CullModeFlags CullMode => CullEnabled ? cullFaces : CullModeFlags.None;

    /// <summary><c>glBlendFunc</c>/<c>glBlendFuncSeparate</c> of a named mode: every attachment's factors, add equations.</summary>
    public void SetBlendMode(EnumBlendMode mode)
    {
        _blendSnapshots.Clear();
        (BlendFactor srcColor, BlendFactor dstColor, BlendFactor srcAlpha, BlendFactor dstAlpha) = AttachmentBlend.FactorsFor(mode);
        for (int i = 0; i < _blend.Length; i++)
        {
            _blend[i].SrcColor = srcColor;
            _blend[i].DstColor = dstColor;
            _blend[i].SrcAlpha = srcAlpha;
            _blend[i].DstAlpha = dstAlpha;
            _blend[i].ColorOp = BlendOp.Add;
            _blend[i].AlphaOp = BlendOp.Add;
        }
    }

    /// <summary><c>glEnable/glDisable(GL_BLEND)</c>: the functions stay.</summary>
    public void SetBlendEnabled(bool enabled)
    {
        bool changed = false;
        for (int slot = 0; slot < _blend.Length; slot++)
        {
            if (_blend[slot].Enabled == enabled) continue;
            _blend[slot].Enabled = enabled;
            changed = true;
        }
        if (!changed) return;
        _blendSnapshots.Clear();
    }

    /// <summary><c>glBlendEquationi</c> + <c>glBlendFuncSeparatei</c> with GL tokens.</summary>
    public void SetSlotBlend(int slot, int glEquation, int srcColor, int dstColor, int srcAlpha, int dstAlpha)
    {
        if ((uint)slot >= MaxColorAttachments) return;
        _blendSnapshots.Clear();
        BlendOp op = GlEnums.BlendOpFrom(glEquation);
        _blend[slot].ColorOp = op;
        _blend[slot].AlphaOp = op;
        _blend[slot].SrcColor = GlEnums.BlendFactorFrom(srcColor);
        _blend[slot].DstColor = GlEnums.BlendFactorFrom(dstColor);
        _blend[slot].SrcAlpha = GlEnums.BlendFactorFrom(srcAlpha);
        _blend[slot].DstAlpha = GlEnums.BlendFactorFrom(dstAlpha);
    }

    /// <summary>Sets the global writable RGBA channel mask and invalidates cached attachment snapshots.</summary>
    /// <param name="r">Whether red is writable.</param>
    /// <param name="g">Whether green is writable.</param>
    /// <param name="b">Whether blue is writable.</param>
    /// <param name="a">Whether alpha is writable.</param>
    public void SetColorMask(bool r, bool g, bool b, bool a)
    {
        ColorComponentFlags next = (r ? ColorComponentFlags.RBit : 0) | (g ? ColorComponentFlags.GBit : 0) |
                    (b ? ColorComponentFlags.BBit : 0) | (a ? ColorComponentFlags.ABit : 0);
        bool changed = false;
        for (int slot = 0; slot < _blend.Length; slot++)
        {
            if (_blend[slot].WriteMask == next) continue;
            _blend[slot].WriteMask = next;
            changed = true;
        }
        if (!changed) return;
        _blendSnapshots.Clear();
    }

    internal bool SlotBlendEnabled(int slot) => _blend[slot].Enabled;
    internal ColorComponentFlags SlotColorMask(int slot) => _blend[slot].WriteMask;
    internal void SetSlotBlendEnabled(int slot, bool enabled)
    { _blend[slot].Enabled = enabled; _blendSnapshots.Clear(); }
    internal void SetSlotColorMask(int slot, bool r, bool g, bool b, bool a)
    {
        _blend[slot].WriteMask = (r ? ColorComponentFlags.RBit : 0) | (g ? ColorComponentFlags.GBit : 0) |
            (b ? ColorComponentFlags.BBit : 0) | (a ? ColorComponentFlags.ABit : 0);
        _blendSnapshots.Clear();
    }

    /// <summary>
    /// One attachment as a draw into <paramref name="framebufferId" /> applies it: the stated
    /// functions and enable, written only when the attachment is a selected draw buffer and
    /// the colour mask allows it.
    /// </summary>
    /// <param name="framebufferId">Backend target identifier whose stated draw-buffer mask selects writable attachments.</param>
    /// <param name="slot">Zero-based color attachment slot.</param>
    /// <returns>Effective state, or a zero-write state for an unsupported slot.</returns>
    /// <remarks>Separate UI targets use the retained premultiplied blend conversion.</remarks>
    public AttachmentBlend AttachmentFor(int framebufferId, int slot)
    {
        if ((uint)slot >= MaxColorAttachments) return new AttachmentBlend { WriteMask = 0 };
        AttachmentBlend blend = _blend[slot];
        if (((DrawBuffers(framebufferId) >> slot) & 1) == 0) blend.WriteMask = 0;
        if (IsUiImage(framebufferId)) blend = blend.ForUiImage();
        return blend;
    }

    /// <summary>
    /// An immutable snapshot for a pipeline description. Pipeline entries retain
    /// the array, so invalidation drops this cache's reference without changing
    /// descriptions already recorded for earlier draws.
    /// </summary>
    public AttachmentBlend[] BlendFor(int framebufferId, int count)
    {
        var key = (framebufferId, count);
        if (_blendSnapshots.TryGetValue(key, out AttachmentBlend[]? snapshot))
            return snapshot;

        Span<AttachmentBlend> values = stackalloc AttachmentBlend[count];
        for (int i = 0; i < count; i++) values[i] = AttachmentFor(framebufferId, i);
        var signature = new BlendSignature(values);
        if (!_recentBlendValues.TryGetValue(signature, out snapshot))
        {
            if (_recentBlendValues.Count >= BlendValueLimit) _recentBlendValues.Clear();
            snapshot = values.ToArray();
            _recentBlendValues.Add(signature, snapshot);
        }
        _blendSnapshots.Add(key, snapshot);
        return snapshot;
    }

    /// <summary>
    /// World/UI separation: the UI image's target while the platform's UI scope is open, 0 otherwise
    /// (VulkanClientPlatform.UiSeparation.cs). While it is set, Default means that image.
    /// </summary>
    private int _uiImageFramebuffer;
    public int UiImageFramebuffer
    {
        get => _uiImageFramebuffer;
        set
        {
            if (_uiImageFramebuffer == value) return;
            _uiImageFramebuffer = value;
            _blendSnapshots.Clear();
        }
    }

    /// <summary>Whether a draw into <paramref name="framebufferId" /> lands in the UI image.</summary>
    public bool IsUiImage(int framebufferId) =>
        UiImageFramebuffer > 0 &&
        (framebufferId == Graph.PassDeclaration.DefaultFramebuffer || framebufferId == UiImageFramebuffer);

    public void SetDrawBuffers(int framebufferId, uint mask)
    {
        _drawBufferRoutes.Remove(framebufferId);
        ColorRoutesChanged?.Invoke(framebufferId, null);
        if (_drawBuffers.TryGetValue(framebufferId, out uint current) && current == mask) return;
        _drawBuffers[framebufferId] = mask;
        _blendSnapshots.Clear();
    }

    internal void SetDrawBufferRoutes(int framebufferId, int[] routes)
    {
        uint mask = 0;
        bool remapped = false;
        for (int i = 0; i < routes.Length; i++)
            if (routes[i] >= 0) { mask |= 1u << i; remapped |= routes[i] != i; }
        if (!remapped) { SetDrawBuffers(framebufferId, mask); return; }
        _drawBufferRoutes[framebufferId] = (int[])routes.Clone();
        _drawBuffers[framebufferId] = mask;
        ColorRoutesChanged?.Invoke(framebufferId, routes);
        _blendSnapshots.Clear();
    }

    internal int DrawBufferAttachment(int framebufferId, int output) =>
        _drawBufferRoutes.TryGetValue(framebufferId, out int[]? routes) ? routes[output] :
            (DrawBuffers(framebufferId) & (1u << output)) != 0 ? output : -1;

    internal int[]? CaptureDrawBufferRoutes(int framebufferId) =>
        _drawBufferRoutes.TryGetValue(framebufferId, out int[]? routes) ? (int[])routes.Clone() : null;

    internal void RestoreDrawBuffers(int framebufferId, uint mask, int[]? routes)
    {
        if (routes is null) SetDrawBuffers(framebufferId, mask);
        else
        {
            _drawBufferRoutes[framebufferId] = (int[])routes.Clone();
            _drawBuffers[framebufferId] = mask;
            ColorRoutesChanged?.Invoke(framebufferId, routes);
            _blendSnapshots.Clear();
        }
    }

    public uint DrawBuffers(int framebufferId) =>
        _drawBuffers.TryGetValue(framebufferId, out uint mask) ? mask : 1u;

    internal AttachmentBlend RawBlend(int slot) => _blend[slot];
    internal void SetSlotBlendSeparate(int slot, int equationRgb, int equationAlpha, int srcRgb, int dstRgb, int srcAlpha, int dstAlpha)
    {
        if ((uint)slot >= MaxColorAttachments) return;
        SetSlotBlend(slot, equationRgb, srcRgb, dstRgb, srcAlpha, dstAlpha);
        _blend[slot].AlphaOp = equationAlpha switch
        {
            32774 => BlendOp.Add, 32778 => BlendOp.Subtract, 32779 => BlendOp.ReverseSubtract,
            32775 => BlendOp.Min, 32776 => BlendOp.Max,
            _ => throw new ArgumentOutOfRangeException(nameof(equationAlpha))
        };
        _blendSnapshots.Clear();
    }

    public void ForgetFramebuffer(int framebufferId)
    {
        _drawBuffers.Remove(framebufferId);
        _drawBufferRoutes.Remove(framebufferId);
        _blendSnapshots.Clear();
    }

    public void BindTexture(int unit, int textureId)
    {
        if ((uint)unit < MaxTextureUnits) _unitTextures[unit] = textureId;
    }

    public int TextureAt(int unit) => (uint)unit < MaxTextureUnits ? _unitTextures[unit] : 0;

    internal void BindTextureTarget(int unit, int texture, int target)
    {
        if ((uint)unit >= MaxTextureUnits) return;
        if (target == 0x806F) _unitVolumes[unit] = texture;
        else if (target == 0x8513) _unitCubes[unit] = texture;
        else _unitTextures[unit] = texture;
    }

    internal int TextureAt(int unit, TextureKind kind) => (uint)unit >= MaxTextureUnits ? 0 : kind switch
    { TextureKind.Texture3D => _unitVolumes[unit], TextureKind.TextureCube or TextureKind.ShadowCube => _unitCubes[unit], _ => _unitTextures[unit] };

    internal bool HasTexture(int texture) => _unitTextures.Contains(texture) || _unitVolumes.Contains(texture) || _unitCubes.Contains(texture);
    internal void ForgetTexture(int texture)
    {
        for (int unit = 0; unit < MaxTextureUnits; unit++)
        {
            if (_unitTextures[unit] == texture) _unitTextures[unit] = 0;
            if (_unitVolumes[unit] == texture) _unitVolumes[unit] = 0;
            if (_unitCubes[unit] == texture) _unitCubes[unit] = 0;
        }
    }

    public void BindSampler(int unit, int samplerId)
    {
        if ((uint)unit < MaxTextureUnits) _unitSamplers[unit] = samplerId;
    }

    public int SamplerAt(int unit) => (uint)unit < MaxTextureUnits ? _unitSamplers[unit] : 0;
}

/// <summary>
/// One draw of a program recorded natively from a <see cref="StatedRenderState" /> into an
/// explicit target: the generic native draw (VulkanClientPlatform.NativeStated.cs) and the GPU
/// tests' GL-shaped helpers both record through here, so the tests exercise the route the client's
/// unrecognised draws take.
///
/// What it states, and from where:
/// - target: the framebuffer identifier passed to <see cref="Record" />; every colour slot attached to it on the device is in
///   the pass (not the FrameBufferRef's own list: the OIT accumulation targets are attached to
///   Transparent at slots 3-5 without being in its ColorTextureIds, and a pass without them drops the
///   accumulated colour - 2026-09-17, water drew black until the slots came from the attachments);
///   the draw buffers stated for that target become per-attachment write masks (decision 4);
/// - blend, colour mask, depth, cull, line width, polygon mode, viewport and scissor: the stated state;
/// - textures: per sampler, the texture on the unit the program points it at (its SetSamplerUnit
///   mapping, else the sampler's declaration order), with the unit's standalone sampler if one is bound;
/// - the depth attachment of the target sampled with depth writes off is read in the read-only
///   layout (SamplesBoundDepth); sampled while written, the draw is refused.
/// </summary>
internal static class StatedDraw
{
    /// <summary>Sampled textures up to this count live on the stack; a larger program allocates.</summary>
    private const int StackTextureLimit = 16;

    /// <summary>Distinct target ids before <see cref="StatedPassNames" /> starts over; ids grow with each target rebuild.</summary>
    private const int StatedPassNameLimit = 256;

    /// <summary>"Stated/&lt;target&gt;" per target id, so an undeclared draw does not build its pass name each time.</summary>
    private static readonly Dictionary<int, string> StatedPassNames = new();

    /// <summary>
    /// Records the draw. <paramref name="meshId" /> 0 is the fullscreen triangle;
    /// <paramref name="starts" /> is a pool's multi-draw. False with a reason: nothing was recorded.
    /// <paramref name="declared" /> names the pass the draw belongs to (its name, slots, reads and
    /// flags); without one the draw opens "Stated/&lt;target&gt;" over every attached slot.
    /// </summary>
    internal static bool Record(VulkanDevice device, StatedRenderState stated, int programId, int framebufferId,
        int meshId, int instances, int[]? starts, int[]? sizes, int groupCount, out string? refusal,
        PassDeclaration? declared = null, bool requirePipeline = false, FrontFace? frontFace = null, int? blendTarget = null)
    {
        refusal = null;
        RenderTargetFormats? all = device.NativeTargetFormats(framebufferId, uint.MaxValue, !stated.FramebufferSrgb);
        if (all == null) return Refused("framebuffer " + framebufferId + " does not exist", out refusal);
        int attached = all.ColorFormats.Length;
        uint allSlots = attached >= 32 ? uint.MaxValue : (1u << attached) - 1u;
        uint slots = allSlots;
        if (declared != null) slots &= declared.ColorSlots;

        int layoutId = meshId > 0 ? device.NativeMeshLayoutId(meshId) : MeshManager.EmptyLayoutId;
        if (layoutId < 0) return Refused("the mesh has no layout", out refusal);

        // Every sampler the program declares, from the unit it points at.
        string[] names = device.SamplerNamesOf(programId);
        int[] samplerUnits = device.NativeSamplerUnitsOf(programId);
        int depthTexture = device.NativeFramebufferDepthTexture(framebufferId);
        bool samplesBoundDepth = false;
        Span<int> reads = names.Length <= StackTextureLimit ? stackalloc int[names.Length] : new int[names.Length];
        Span<int> units = stackalloc int[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            units[i] = i < samplerUnits.Length ? samplerUnits[i] : -1;
            reads[i] = stated.TextureAt(units[i], device.NativeSamplerKind(programId, i));
            if (reads[i] != 0 && reads[i] == depthTexture)
            {
                if (stated.DepthWrite && stated.DepthTest)
                {
                    return Refused("it samples the depth attachment it writes", out refusal);
                }
                samplesBoundDepth = true;
            }
        }

        // A colour slot the draw samples while its draw buffer is off leaves the pass: GL reads it as
        // any texture (the composition writes Primary 0 and reads Primary 1). With its draw buffer on
        // it stays, and the device samples a copy of it (feedback).
        uint drawBuffers = stated.DrawBuffers(framebufferId);
        for (int slot = 0; slot < attached && slot < 32; slot++)
        {
            if (((drawBuffers >> slot) & 1) != 0 || ((slots >> slot) & 1) == 0) continue;
            int attachment = device.NativeFramebufferColorTexture(framebufferId, slot);
            if (attachment != 0 && reads.Contains(attachment)) slots &= ~(1u << slot);
        }
        // Every attached slot states exactly the formats already read for the whole target.
        RenderTargetFormats? formats = slots == allSlots ? all : device.NativeTargetFormats(framebufferId, slots, !stated.FramebufferSrgb);
        if (formats == null) return Refused("no formats for framebuffer " + framebufferId, out refusal);

        var description = stated.DrawPipelineRequest;
        description.ProgramId = programId;
        description.FrontFace = frontFace ?? RenderLimits.FrontFace;
        description.Blend = stated.BlendFor(blendTarget ?? framebufferId, Math.Max(formats.ColorFormats.Length, 1));
        description.DepthTest = stated.DepthTest;
        description.DepthWrite = stated.DepthWrite && !samplesBoundDepth;
        description.DepthCompare = stated.DepthCompare;
        description.StencilTest = stated.StencilTest;
        description.StencilFront = stated.StencilFront;
        description.StencilBack = stated.StencilBack;
        description.BlendConstants = stated.BlendConstants;
        description.RasterizerDiscard = stated.RasterizerDiscard;
        description.Cull = stated.CullMode;
        description.Topology = meshId > 0 ? device.NativeMeshTopology(meshId) : PrimitiveTopology.TriangleList;
        description.PolygonMode = stated.Wireframe ? PolygonMode.Line : PolygonMode.Fill;
        description.LineWidth = stated.LineWidth;
        description.DepthBiasConstant = (stated.Wireframe ? stated.PolygonOffsetLine : stated.PolygonOffsetFill) ? stated.PolygonOffsetUnits : 0f;
        description.DepthBiasSlope = (stated.Wireframe ? stated.PolygonOffsetLine : stated.PolygonOffsetFill) ? stated.PolygonOffsetFactor : 0f;
        description.VertexLayoutId = layoutId;
        description.SamplesBoundDepth = samplesBoundDepth;
        description.Targets = formats;
        NativePipeline? pipeline = device.RequestNativePipeline(description, out string error, reuseDescription: true);
        if (pipeline == null) return Refused(error, out refusal);

        Span<NativeTexture> textures = names.Length <= StackTextureLimit
            ? stackalloc NativeTexture[names.Length]
            : new NativeTexture[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            int sampler = stated.SamplerAt(units[i]);
            textures[i] = new NativeTexture(pipeline.SamplerAt(i), reads[i],
                sampler != 0 ? device.NativeStandaloneSampler(sampler) : null);
        }

        int declaredCount = declared?.Reads.Length ?? 0;
        int capacity = declaredCount == 0 ? 0 : declaredCount + reads.Length;
        Span<int> merged = capacity <= 2 * StackTextureLimit ? stackalloc int[capacity] : new int[capacity];
        ReadOnlySpan<int> passReads = declaredCount == 0 ? reads : merged[..MergeReads(declared!.Reads, reads, merged)];
        Rect2D viewport = stated.Viewport;
        var pass = stated.DrawPassRequest;
        pass.Name = declared?.Name ?? StatedPassName(framebufferId);
        pass.FramebufferId = framebufferId;
        pass.ColorSlots = slots;
        pass.TransientSlots = declared?.TransientSlots ?? 0;
        pass.Flags = declared?.Flags ?? PassFlags.AllowSplit;
        pass.LinearColorAttachments = !stated.FramebufferSrgb;
        pass.ViewportX = viewport.Offset.X;
        pass.ViewportY = viewport.Offset.Y;
        pass.ViewportWidth = (int)viewport.Extent.Width;
        pass.ViewportHeight = (int)viewport.Extent.Height;
        pass.Scissor = stated.ScissorEnabled ? stated.Scissor : null;
        if (meshId > 0 && starts == null && instances == 1 &&
            device.TryRightPrefix(pass, pipeline, meshId, textures, passReads)) return true;

        try
        {
            bool drawn = device.BeginNativePass(pass, passReads) && (meshId <= 0
                ? device.DrawNativeFullscreen(pipeline, textures, requirePipeline)
                : starts != null
                    ? device.DrawNativeMeshMulti(pipeline, meshId, starts, sizes!, groupCount, textures)
                    : device.DrawNativeMeshInstanced(pipeline, meshId, instances, textures));
            if (!drawn && refusal == null) refusal = device.NativeDrawRefusal ?? "native draw declined";
            return drawn;
        }
        finally
        {
            // Release the borrowed description while keeping the rendering scope for coalescing.
            device.EndNativePass(keepScope: true);
        }
    }

    private static string StatedPassName(int framebufferId)
    {
        if (StatedPassNames.TryGetValue(framebufferId, out string? name)) return name;
        if (StatedPassNames.Count >= StatedPassNameLimit) StatedPassNames.Clear();
        name = "Stated/" + framebufferId;
        StatedPassNames.Add(framebufferId, name);
        return name;
    }

    private static bool Refused(string reason, out string? refusal)
    {
        refusal = reason;
        return false;
    }

    private static int MergeReads(ReadOnlySpan<int> declared, ReadOnlySpan<int> sampled, Span<int> merged)
    {
        declared.CopyTo(merged);
        int next = declared.Length;
        foreach (int read in sampled)
        {
            if (!merged[..next].Contains(read))
                merged[next++] = read;
        }
        return next;
    }
}
