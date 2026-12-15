using System;
using System.Collections.Generic;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Shaders;
using Silk.NET.Vulkan;
using VulkanStory.Contracts;

using Buffer = Silk.NET.Vulkan.Buffer;

namespace VulkanStory.Render.Vulkan;

/// <summary>Occlusion queries, texture readback and framebuffer capture portion of the renderer.</summary>
public sealed unsafe partial class VulkanDevice
{
    // -------------------------------------------------------------------- queries

    private QueryRing _queryRing = null!;
    private ReadbackManager _readbacks = null!;

    internal readonly record struct AlphaProbe(ReadbackTicket Ticket, int Slot, uint Generation,
        int X, int Y, int Width, int Height);

    // Record a small probe on the regular frame submission, never a partial
    // submit or wait. Dialog targets are RGBA8 and sampled with nearest filtering.
    internal AlphaProbe? RecordAlphaProbe(int textureId, int x, int y)
    {
        if (!_frameActive || _textures.Get(textureId) is not { Format: Format.R8G8B8A8Unorm } texture) return null;
        const int radius = 16;
        int left = Math.Max(0, x - radius), top = Math.Max(0, y - radius);
        int width = Math.Min((int)texture.Width, x + radius) - left;
        int height = Math.Min((int)texture.Height, y + radius) - top;
        if (width <= 0 || height <= 0) return null;
        EndNativePass();
        _targets.FlushPendingClears(Commands, texture);
        _targets.EndRendering(Commands);
        int slot = _frames.Current.Index;
        var ticket = _readbacks.CopyToHost(texture, left, top, (uint)width, (uint)height,
            ImageAspectFlags.ColorBit, (ulong)(width * height * 4));
        return new(ticket, slot, _readbacks.Generation(slot), left, top, width, height);
    }

    internal bool? TryReadAlphaProbe(AlphaProbe probe, int x, int y)
    {
        x -= probe.X;
        y -= probe.Y;
        if ((uint)x >= probe.Width || (uint)y >= probe.Height) return null;
        return _readbacks.TryReadByte(probe.Ticket, probe.Slot, probe.Generation,
            (ulong)(4 * (y * probe.Width + x) + 3)) is { } alpha ? alpha != 0 : null;
    }

    /// <summary>Whether occlusion queries count samples exactly. Tests only.</summary>
    internal bool PreciseOcclusionForTests => _context.Capabilities.OcclusionQueryPrecise;

    /// <summary>Occlusion query pools across every frame slot. Tests only.</summary>
    internal int OcclusionQueryPoolsForTests => _queryRing.PoolCount;

    /// <summary>Creates a logical renderer occlusion-query ID.</summary>
    public int CreateOcclusionQuery() => _queryRing.Create();

    // ---------------------------------------------------------- occlusion depth (PERF-03)

    private Culling.OcclusionDepth? _occlusionDepth;
    private readonly Culling.OcclusionDepth?[] _stereoOcclusionDepths = new Culling.OcclusionDepth?[2];
    internal int TerrainEyeIndex { get; set; } = -1;

    /// <summary>The terrain occlusion depth pyramid owner, created on first use.</summary>
    internal Culling.OcclusionDepth OcclusionDepth => TerrainEyeIndex is >= 0 and < 2
        ? StereoOcclusion(TerrainEyeIndex)
        : _occlusionDepth ??= new Culling.OcclusionDepth(this, _frames.FramesInFlight);

    internal Culling.OcclusionDepth StereoOcclusion(int eye) =>
        _stereoOcclusionDepths[eye] ??= new Culling.OcclusionDepth(this, _frames.FramesInFlight, preferRawDepth: true);

    internal Culling.OcclusionCollectTiming? StereoOcclusionCollectTiming(int eye) =>
        _stereoOcclusionDepths[eye]?.LastCollectTiming;

    internal List<(int Slot, ulong Bytes, string Memory, bool CachedCoherentCompatible)> StereoOcclusionReadbackMemory(int eye)
    {
        var result = new List<(int, ulong, string, bool)>();
        if (_stereoOcclusionDepths[eye] is not { } depth) return result;
        var buffers = depth.ReadbackBuffers;
        const MemoryPropertyFlags cachedCoherent = MemoryPropertyFlags.HostVisibleBit |
            MemoryPropertyFlags.HostCoherentBit | MemoryPropertyFlags.HostCachedBit;
        for (int slot = 0; slot < buffers.Length; slot++)
        {
            if (buffers[slot] is not { } buffer) continue;
            var type = _context.Allocator.AllocationMemoryType(buffer.Allocation);
            var requirements = VulkanAllocator.BufferRequirements(_context, buffer.Handle, out _);
            result.Add((slot, buffer.Size, type is { } actual ? $"{actual.TypeIndex} ({actual.Flags})" : "unavailable",
                _context.Allocator.HasMemoryType(requirements.MemoryTypeBits, cachedCoherent, avoid: 0)));
        }
        return result;
    }

    internal long StereoOcclusionCollectWallTicks { get; private set; }

    private void CollectStereoOcclusion(int slotIndex, bool measure)
    {
        long started = measure ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var left = _stereoOcclusionDepths[0];
        var right = _stereoOcclusionDepths[1];
        if (!standaloneGlRecording &&
            left is not null && right is not null &&
            left.HasPendingCapture(slotIndex) && right.HasPendingCapture(slotIndex))
        {
            // The slot is complete; each job reads its own buffer and both finish before slot reuse.
            System.Threading.Tasks.Parallel.Invoke(
                () => left.Collect(slotIndex, measure),
                () => right.Collect(slotIndex, measure));
        }
        else
        {
            left?.Collect(slotIndex, measure);
            right?.Collect(slotIndex, measure);
        }
        StereoOcclusionCollectWallTicks = measure ? System.Diagnostics.Stopwatch.GetTimestamp() - started : 0;
    }

    internal void ResetTerrainOcclusion()
    {
        _occlusionDepth?.Reset();
        foreach (var depth in _stereoOcclusionDepths) depth?.Reset();
    }

    /// <summary>A persistently mapped host buffer a caller owns for its own readbacks (the shared arena can be replaced mid-frame).</summary>
    internal VulkanBuffer CreateReadbackBuffer(ulong size) => ReadbackManager.CreateHostBuffer(_context, size);

    /// <summary>Index of the frame slot being recorded.</summary>
    internal int CurrentFrameSlot => _frames.Current.Index;

    /// <summary>Retires a buffer once no submitted frame can still write it.</summary>
    internal void DeferBufferDeletion(VulkanBuffer buffer) => _frames.DeferDeletion(buffer);

    /// <summary>
    /// Records a copy of level 0 of a colour texture into <paramref name="destination" /> at offset 0 (closing any open rendering
    /// scope) and returns the slot whose next frame start finds the bytes complete.
    /// </summary>
    internal int CopyTextureToReadbackBuffer(int textureId, uint width, uint height, VulkanBuffer destination)
    {
        VulkanTexture texture = _textures.Get(textureId) ?? throw new InvalidOperationException("readback texture missing");
        CommandBuffer commandBuffer = Commands;
        // A clear-only raster can still hold a deferred load-op clear.
        FlushPendingClears(textureId);
        _targets.EndRendering(commandBuffer);
        ImageLayout restore = texture.Layout;
        _textures.TransitionTexture(commandBuffer, texture, ImageLayout.TransferSrcOptimal);
        var region = new BufferImageCopy
        {
            BufferOffset = 0,
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageExtent = new Extent3D(width, height, 1),
        };
        _context.Api.CmdCopyImageToBuffer(commandBuffer, texture.Image, ImageLayout.TransferSrcOptimal, destination.Handle, 1, &region);
        ulong copied = (ulong)width * height * (ulong)TextureReadbackFormats.BytesPerTexel(texture.Format);
        ReadbackManager.RecordHostReadBarrier(_context, commandBuffer, destination, 0, copied);
        if (restore != ImageLayout.Undefined) _textures.TransitionTexture(commandBuffer, texture, restore);
        return _frames.Current.Index;
    }

    /// <summary>Starts a known logical occlusion query in the current frame/rendering scope.</summary>
    public void BeginOcclusionQuery(int queryId)
    {
        if (!_frameActive || !_queryRing.CanBegin(queryId)) return;

        // The slot's pools are reset at frame start, before any scope opens, so
        // the query begins inside the scope the covered draw uses. Only a pool
        // created just now needs a reset here, and a reset has to happen outside
        // a scope: one restart per pool ever, never in steady state. If the
        // scope later closes before the query ends, the ring's scope hooks
        // suspend it and resume it in the next scope.
        CommandBuffer commandBuffer = Commands;
        if (_queryRing.NextNeedsPool)
        {
            _targets.EndRendering(commandBuffer);
            _queryRing.AddPool(commandBuffer);
        }
        // No scope is opened for it: a query begun outside one is suspended and starts in the next
        // scope that opens - the native pass of the draw it covers (QueryRing.OnScopeOpened).
        _queryRing.Begin(queryId, commandBuffer, _targets.RenderingActive);
    }

    /// <summary>Ends the active logical occlusion query while preserving segmented query results.</summary>
    public void EndOcclusionQuery(int queryId)
    {
        if (_frameActive) _queryRing.End(queryId, _frames.Current.FrameValue, Commands);
    }

    /// <summary>
    /// GL_QUERY_RESULT_AVAILABLE without any wait: true once the Frame timeline
    /// passed the command buffer that ended the query, a frame or two later.
    /// </summary>
    public bool IsQueryResultAvailable(int queryId) => _queryRing.IsResultAvailable(queryId);

    /// <summary>
    /// The samples the latest query counted. Never waits and never submits: the
    /// client polls availability first (sun glare does), and a result asked for
    /// early returns the previous query's count, or "all visible" if there was
    /// none - for a query that gates culling or glare, the cheap failure.
    /// </summary>
    public int GetQueryResult(int queryId) => _queryRing.GetResult(queryId);

    /// <summary>
    /// Submits everything the frame has recorded so far and keeps recording it in
    /// the same slot, so a readback queued next sees work the frame already issued.
    /// The open upload batch rides along, first. No wait, no new slot, no frame
    /// counter increment: arena cursors and uniform snapshots carry on.
    /// </summary>
    private ulong SubmitPartial()
    {
        _targets.EndRendering(Commands);
        _bindless?.Flush();
        ulong submitted = _frames.SubmitPartial();
        // Partial readback starts a fresh command buffer. Dynamic graphics state
        // recorded in the previous buffer must be emitted again before drawing.
        _dynamicState.Invalidate();
        Checkpoint(Commands, CheckpointMarker.FrameBegin(_frameCounter));
        return submitted;
    }

    /// <summary>Releases the logical query ID through the query-ring owner.</summary>
    public void DeleteQuery(int queryId) => _queryRing.Delete(queryId);

    // ------------------------------------------------------------------- readback

    /// <summary>
    /// Reads back every texture VULKANSTORY_DUMP_TEXTURES asked for. Debug only; see
    /// <see cref="TextureDump" /> for why it exists.
    /// </summary>
    private void DumpRequestedTextures()
    {
        foreach (int textureId in TextureDump.Take())
        {
            VulkanTexture? texture = _textures.Get(textureId);
            if (texture == null)
            {
                RenderTrace.Write("texture dump: no texture " + textureId);
                continue;
            }

            int width = (int)texture.Width;
            int height = (int)texture.Height;
            byte[] data = ReadBackLevel0(texture);

            bool bgra = texture.Format is Format.B8G8R8A8Unorm or Format.B8G8R8A8Srgb;
            bool written = TextureDump.Write(textureId, width, height, bgra, texture.Format, data);
            if (written) TextureDump.Complete(textureId);

            RenderTrace.Write("texture dump: " + textureId + " " + width + "x" + height +
                " " + texture.Format + " mips=" + texture.MipLevels + " -> " + (written ? "ok" : "failed"));
        }
    }

    /// <summary>Level 0 of a texture through the dump path's readback. Tests only.</summary>
    internal byte[] ReadBackLevel0ForTests(int textureId) =>
        ReadBackLevel0(_textures.Get(textureId) ?? throw new ArgumentException("no texture " + textureId));

    /// <summary>One mip level of a texture through the in-frame readback. Tests only; a frame must be open.</summary>
    internal byte[] ReadBackLevelForTests(int textureId, uint mipLevel)
    {
        VulkanTexture texture = _textures.Get(textureId) ?? throw new ArgumentException("no texture " + textureId);
        if (!_frameActive) throw new InvalidOperationException("a mip readback needs an open frame");
        uint width = Math.Max(1, texture.Width >> (int)mipLevel);
        uint height = Math.Max(1, texture.Height >> (int)mipLevel);
        ulong bytes = (ulong)width * height * (ulong)BytesPerPixel(texture.Format);
        var data = new byte[bytes];
        _targets.FlushPendingClears(Commands, texture);
        _targets.EndRendering(Commands);
        ReadbackTicket ticket = _readbacks.CopyToHost(texture, 0, 0, width, height, texture.Aspect, bytes, mipLevel);
        SubmitPartial();
        fixed (byte* destination = data) _readbacks.WaitAndCopy(ticket, (IntPtr)destination);
        return data;
    }

    /// <summary>Copies level zero to host memory as raw texels in image format and GL row order, using the depth aspect for depth images.</summary>
    /// <remarks>Inside an active frame the partial readback path leaves the frame open; outside a frame this uses an immediate GPU submission.</remarks>
    private byte[] ReadBackLevel0(VulkanTexture texture)
    {
        int width = (int)texture.Width;
        int height = (int)texture.Height;
        ulong bytes = (ulong)width * (ulong)height * (ulong)BytesPerPixel(texture.Format);
        ImageAspectFlags aspect = (texture.Aspect & ImageAspectFlags.DepthBit) != 0
            ? ImageAspectFlags.DepthBit
            : ImageAspectFlags.ColorBit;

        byte[] data = new byte[bytes];
        fixed (byte* destination = data)
        {
            ReadBack(texture, 0, 0, (uint)width, (uint)height, aspect, bytes, (IntPtr)destination);
        }
        return data;
    }

    /// <summary>
    /// The one readback path: screenshots, the texture dump and the parity dump.
    ///
    /// Inside a frame the open scope closes, the copy is recorded into the frame
    /// itself (into the slot's readback arena), the recorded part is submitted
    /// with <see cref="SubmitPartial" /> and the caller waits on that single Frame
    /// timeline value; the frame carries on in the same slot, so every draw after
    /// the read still reaches the screen. Between frames the copy is appended to
    /// the open upload batch (after every upload recorded so far), which is
    /// submitted on its own; the queue runs it after every frame already submitted,
    /// so waiting on its Transfer value is enough. Neither path waits for the
    /// whole device.
    /// </summary>
    private void ReadBack(VulkanTexture texture, int x, int y, uint width, uint height,
        ImageAspectFlags aspect, ulong bytes, IntPtr destination, uint mipLevel = 0)
    {
        if (_frameActive)
        {
            _targets.FlushPendingClears(Commands, texture);
            _targets.EndRendering(Commands);
            ReadbackTicket ticket = _readbacks.CopyToHost(texture, x, y, width, height, aspect, bytes, mipLevel);
            SubmitPartial();
            _readbacks.WaitAndCopy(ticket, destination);
            return;
        }

        // The copy writes whole texels of the selected aspect whatever the caller
        // sized its destination for; the buffer holds them all, the caller gets its bytes.
        ulong copied = (ulong)width * height * (ulong)TextureReadbackFormats.BytesPerTexel(texture.Format, aspect);
        ulong handed = Math.Min(bytes, copied);
        using var readback = ReadbackManager.CreateHostBuffer(_context, Math.Max(bytes, copied));

        ImageLayout restore = texture.Layout;
        CommandBuffer commandBuffer = _uploads.BeginRecording(inlineInFrame: false);
        try
        {
            _textures.TransitionTexture(commandBuffer, texture, ImageLayout.TransferSrcOptimal);

            var region = new BufferImageCopy
            {
                ImageSubresource = new ImageSubresourceLayers(aspect, mipLevel, texture.SamplingLayer ?? 0, 1),
                ImageOffset = new Offset3D(x, y, 0),
                ImageExtent = new Extent3D(width, height, 1),
            };
            _context.Api.CmdCopyImageToBuffer(commandBuffer, texture.Image,
                ImageLayout.TransferSrcOptimal, readback.Handle, 1, &region);

            ReadbackManager.RecordHostReadBarrier(_context, commandBuffer, readback, 0, copied);

            if (restore != ImageLayout.Undefined) _textures.TransitionTexture(commandBuffer, texture, restore);
        }
        finally
        {
            _uploads.EndRecording();
        }
        ulong transferValue = _uploads.SubmitStandalone();
        _frames.Timeline.WaitForTransfer(transferValue, WaitSite.Readback);

        System.Buffer.MemoryCopy((void*)readback.Mapped, (void*)destination, (long)bytes, (long)handed);
    }

    /// <summary>Reads a real 2D image region for API callers, inside or outside an active frame.</summary>
    internal TextureCaptureData ReadTexturePixels(int textureId, int level, int x, int y, int width, int height)
    {
        ResolveGlTextureLevel(ref textureId, ref level);
        VulkanTexture texture = _textures.Get(textureId) ?? throw new ArgumentException("No live texture.");
        if (texture.Cube || texture.Volume || TextureShape.Of(texture).Layers != 1 || level < 0 || level >= texture.MipLevels)
            throw new ArgumentOutOfRangeException(nameof(level));
        if (x < 0 || y < 0 || width <= 0 || height <= 0 || (long)x + width > Math.Max(1u, texture.Width >> level) ||
            (long)y + height > Math.Max(1u, texture.Height >> level)) throw new ArgumentOutOfRangeException(nameof(width));
        EndNativePass();
        ImageAspectFlags aspect = (texture.Aspect & ImageAspectFlags.DepthBit) != 0 ? ImageAspectFlags.DepthBit : ImageAspectFlags.ColorBit;
        Format readbackFormat = TextureReadbackFormats.AspectFormat(texture.Format, aspect);
        var bytes = new byte[checked(width * height * BytesPerPixel(readbackFormat))];
        fixed (byte* destination = bytes)
            ReadBack(texture, x, y, (uint)width, (uint)height, aspect, (ulong)bytes.Length, (IntPtr)destination, (uint)level);
        return TextureDump.ToParityReadback(readbackFormat, texture.GlInternalFormat, width, height, bytes) ??
            throw new NotSupportedException("GL readback conversion is unavailable for " + texture.Format);
    }

    private void RecordGlInternalFormat(int textureId, int glInternalFormat)
    {
        VulkanTexture? texture = _textures.Get(textureId);
        if (texture != null) texture.GlInternalFormat = glInternalFormat;
    }

    /// <summary>
    /// The capture helper's readback: level 0 in
    /// the representation glGetTexImage produces on the OpenGL path, decoded by
    /// <see cref="TextureDump.ToParityReadback" />. Debug only.
    /// </summary>
    public TextureCaptureData? ReadTextureForParity(int textureId)
    {
        if (!_frameActive) return null;
        VulkanTexture? texture = _textures.Get(textureId);
        if (texture == null || texture.Cube || TextureShape.Of(texture).Layers > 1) return null;
        if (!TextureReadbackFormats.HasParityDecoder(texture.Format)) return null;
        if (texture.BorrowedImage && (texture.Usage & ImageUsageFlags.TransferSrcBit) == 0) return null;

        byte[] data = ReadBackLevel0(texture);
        if (texture.BorrowedImage) RestoreGlRows(data, (int)texture.Width);
        int glInternalFormat = texture.GlInternalFormat != 0
            ? texture.GlInternalFormat
            : TextureDump.GlInternalFormatOf(texture.Format);
        TextureCaptureData? readback = TextureDump.ToParityReadback(texture.Format, glInternalFormat,
            (int)texture.Width, (int)texture.Height, data);
        RenderTrace.Write("parity dump: texture " + textureId + " " + texture.Width + "x" + texture.Height +
            " " + texture.Format + " -> " + (readback != null ? "ok" : "undecodable"));
        return readback;
    }

    // Simulated eye storage is top-first. GL observers consume bottom-first rows.
    private static void RestoreGlRows(byte[] data, int width)
    {
        int stride = checked(width * 4);
        byte[] row = new byte[stride];
        for (int top = 0, bottom = data.Length - stride; top < bottom; top += stride, bottom -= stride)
        {
            Array.Copy(data, top, row, 0, stride);
            Array.Copy(data, bottom, data, top, stride);
            Array.Copy(row, 0, data, bottom, stride);
        }
    }

    /// <summary>Debug parity readback of a bounded level-zero region in the same retained row order as a whole texture.</summary>
    public TextureCaptureData? ReadTextureForParity(int textureId, int x, int y, int width, int height)
    {
        if (!_frameActive) return null;
        VulkanTexture? texture = _textures.Get(textureId);
        if (texture == null || texture.Cube || TextureShape.Of(texture).Layers > 1 ||
            !TextureReadbackFormats.HasParityDecoder(texture.Format)) return null;
        if (x < 0 || y < 0 || width <= 0 || height <= 0 ||
            (long)x + width > texture.Width || (long)y + height > texture.Height)
            throw new ArgumentOutOfRangeException(nameof(width), "Parity region exceeds its image.");
        if (texture.BorrowedImage)
        {
            if ((texture.Usage & ImageUsageFlags.TransferSrcBit) == 0) return null;
            y = (int)texture.Height - y - height;
        }
        ulong bytes = checked((ulong)width * (ulong)height * (ulong)BytesPerPixel(texture.Format));
        byte[] data = new byte[checked((int)bytes)];
        ImageAspectFlags aspect = (texture.Aspect & ImageAspectFlags.DepthBit) != 0
            ? ImageAspectFlags.DepthBit : ImageAspectFlags.ColorBit;
        fixed (byte* destination = data)
            ReadBack(texture, x, y, (uint)width, (uint)height, aspect, bytes, (IntPtr)destination);
        if (texture.BorrowedImage) RestoreGlRows(data, width);
        int format = texture.GlInternalFormat != 0 ? texture.GlInternalFormat : TextureDump.GlInternalFormatOf(texture.Format);
        return TextureDump.ToParityReadback(texture.Format, format, width, height, data);
    }

    /// <summary>
    /// Bytes per texel for the formats the dump path is expected to see.
    /// Shared with <see cref="TextureDump.Write" />'s decode switch so the
    /// readback size and the reader always agree on the stride.
    /// </summary>
    private static int BytesPerPixel(Format format) => TextureDump.BytesPerTexel(format);

    /// <summary>
    /// The format of the default colour target, so the platform above knows the
    /// channel order the readback hands back rather than assuming one.
    /// </summary>
    internal Format DefaultColorFormat => DefaultColorTexture()?.Format ?? Format.R8G8B8A8Unorm;

    /// <summary>Screenshot/recording boundary: full native texels decoded to BGRA8 in GL row order.</summary>
    internal void ReadFramebufferBgra8(int framebufferId, int x, int y, int width, int height, IntPtr destination)
    {
        if (destination == IntPtr.Zero || width <= 0 || height <= 0) return;
        if (_targets is null) throw new InvalidOperationException("Vulkan framebuffer resources are not initialized.");
        EndNativePass();
        var target = _targets.Get(ResolveNativeFramebuffer(framebufferId)) ??
            throw new InvalidOperationException("Capture has no native framebuffer.");
        var texture = _textures.Get(target.Color[0].TextureId) ??
            throw new InvalidOperationException("Capture has no color attachment zero.");
        if (x < 0 || y < 0 || (long)x + width > texture.Width || (long)y + height > texture.Height)
            throw new ArgumentOutOfRangeException(nameof(width), "Capture rectangle exceeds its native image.");
        if (texture.BorrowedImage)
        {
            if ((texture.Usage & ImageUsageFlags.TransferSrcBit) == 0)
                throw new InvalidOperationException("The acquired headset image cannot be read back.");
            y = (int)texture.Height - y - height;
        }
        var raw = new byte[checked(width * height * BytesPerPixel(texture.Format))];
        fixed (byte* pointer = raw)
            ReadBack(texture, x, y, (uint)width, (uint)height, ImageAspectFlags.ColorBit,
                (ulong)raw.Length, (IntPtr)pointer);
        if (texture.BorrowedImage) RestoreGlRows(raw, width);
        var decoded = TextureDump.ToParityReadback(texture.Format, texture.GlInternalFormat, width, height, raw) ??
            throw new NotSupportedException("Unsupported framebuffer capture format: " + texture.Format);
        byte[] bgra = FramebufferCapture.Bgra8(decoded);
        System.Runtime.InteropServices.Marshal.Copy(bgra, 0, destination, bgra.Length);
    }
}
