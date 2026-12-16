using System.Numerics;
using Silk.NET.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private const float XrOuterRingRadius = .43f;
    private Dictionary<(uint Width, uint Height), EyeRateMaps>? _xrRates;
    private HashSet<(int Eye, string Role, string Pass)>? _xrRateReported;
    private Vector2 _xrRasterGaze;
    private Vector2? _xrRightRasterGaze;
    private bool _resolvingEyeLayer;
    private ulong _xrEyeSequence;
    private int _xrRateEye = -1, _xrMissingGazeReported;
    private bool _xrFoveationModeReported;

    internal void MarkXrEyeSpaceTarget(int framebuffer, string role)
    {
        if (_context.XrShadingRateTile.Width == 0 ||
            _targets.Get(framebuffer) is not { XrEyeSpace: null } target) return;
        _xrRates ??= new();
        var extent = (target.Width, target.Height);
        if (!_xrRates.TryGetValue(extent, out var maps))
        {
            maps = new EyeRateMaps(3 * _frames.FramesInFlight);
            _xrRates.Add(extent, maps);
        }
        ++maps.Targets;
        target.XrEyeSpace = (role, extent.Width, extent.Height);
    }

    private void ReleaseXrEyeSpaceTarget(int framebuffer)
    {
        if (_xrRates == null || _targets.Get(framebuffer)?.XrEyeSpace is not { } eyeSpace) return;
        var extent = (eyeSpace.Width, eyeSpace.Height);
        var maps = _xrRates[extent];
        if (--maps.Targets != 0) return;
        _xrRates.Remove(extent);
        _frames.DeferDeletion(maps);
    }

    internal void SetXrFoveationEye(int eye)
    {
        if (_context.XrShadingRateTile.Width == 0) return;
        if (eye != _xrRateEye && _frameActive) _targets.EndRendering(Commands);
        _xrRateEye = -1;
        if (eye < 0 || OpenXr is not { ShouldRender: true } xr) return;
        bool tracked = xr.HasEyeTracking;
        if (!_xrFoveationModeReported)
        {
            _xrFoveationModeReported = true;
            Console.WriteLine($"VulkanStory OpenXR foveation: {(tracked ? "eye-tracked" : "fixed per-eye center")}.");
        }
        Vector2 gaze = new(.5f);
        if (tracked && !xr.TryGetEyeGaze(eye, out gaze))
        {
            int eyeBit = 1 << eye;
            if (xr is SimulatedXrRuntime && (_xrMissingGazeReported & eyeBit) == 0)
            {
                _xrMissingGazeReported |= eyeBit;
                Console.WriteLine($"VulkanStory OpenXR foveation: simulated eye {eye} kept full rate without gaze.");
            }
            return;
        }
        // Direct composition samples the scene upside down relative to XR UVs.
        _xrRasterGaze = new Vector2(gaze.X, 1f - gaze.Y);
        _xrRightRasterGaze = null;
        if (eye == 0)
        {
            if (!tracked) _xrRightRasterGaze = new Vector2(.5f);
            else if (xr.TryGetEyeGaze(1, out var right))
                _xrRightRasterGaze = new Vector2(right.X, 1f - right.Y);
        }
        ++_xrEyeSequence;
        _xrRateEye = eye;
    }

    // XY is the VRS map's quantized gaze in UVs; ZW scales UV deltas so a
    // length above one is outside the inner rates, even across a whole tile.
    // Zero disables the effect for non-eye targets and temporary gaze loss.
    internal Vector4 XrOuterRingForEffect(int framebuffer)
    {
        if (_xrRateEye < 0 || OpenXr is not { ShouldRender: true } ||
            _targets.Get(framebuffer) is not { XrEyeSpace: { } eyeSpace } target ||
            eyeSpace.Width != target.Width || eyeSpace.Height != target.Height) return default;

        var tile = _context.XrShadingRateTile;
        Vector2 extent = new(target.Width, target.Height);
        float radius = XrOuterRingRadius * Math.Min(target.Width, target.Height)
            + new Vector2(tile.Width, tile.Height).Length();
        return new Vector4(
            QuantizeXrGaze(_xrRasterGaze.X, target.Width, tile.Width) / extent.X,
            QuantizeXrGaze(_xrRasterGaze.Y, target.Height, tile.Height) / extent.Y,
            extent.X / radius, extent.Y / radius);
    }

    private static float QuantizeXrGaze(float gaze, float extent, float tile) =>
        MathF.Round(gaze * extent / (tile * .5f)) * (tile * .5f);

    private ImageView ResolveXrShadingRate(CommandBuffer command, VulkanFramebuffer target)
    {
        if (_resolvingEyeLayer || _xrRateEye < 0 || OpenXr is not { ShouldRender: true } ||
            target.XrEyeSpace is not { } eyeSpace ||
            eyeSpace.Width != target.Width || eyeSpace.Height != target.Height) return default;
        bool paired = target.ViewMask != 0;
        // A full-layer gaze map does not describe a padded eye rectangle.
        if (paired && splitPrimary != null) return default;
        // Never broadcast the left gaze into a view whose sample was lost.
        if (paired && !_xrRightRasterGaze.HasValue) return default;
        var maps = _xrRates![(eyeSpace.Width, eyeSpace.Height)];
        int index = 3 * _frames.Current.Index + (paired ? 2 : _xrRateEye);
        var rate = maps.Slots[index] ??= new EyeRateMap(_context,
            (int)target.Width, (int)target.Height, _context.XrShadingRateTile,
            paired && _context.XrLayeredRates ? 2u : 1u);
        // The frame ring retires this slot before its mapped buffers can be reused.
        if (rate.EyeSequence != _xrEyeSequence)
        {
            if (rate.Fill(_xrRasterGaze, paired ? _xrRightRasterGaze : null)) rate.Upload(command);
            rate.EyeSequence = _xrEyeSequence;
        }
        if (OpenXr is SimulatedXrRuntime)
        {
            string pass = _targets.DeclaredPass?.Name ?? "(implicit)";
            _xrRateReported ??= new();
            if (_xrRateReported.Add((_xrRateEye, eyeSpace.Role, pass)))
                Console.WriteLine($"VulkanStory OpenXR foveation: eye {_xrRateEye} {eyeSpace.Role} {target.Width}x{target.Height} pass {pass}, map mask 0x{rate.RateMask():x}.");
        }
        return rate.Image.View;
    }

    private sealed class EyeRateMaps(int slots) : IDisposable
    {
        public readonly EyeRateMap?[] Slots = new EyeRateMap?[slots];
        public int Targets;

        public void Dispose()
        {
            foreach (var rate in Slots) rate?.Dispose();
        }
    }

    private sealed class EyeRateMap : IDisposable
    {
        public ulong EyeSequence;
        private readonly VulkanContext _context;
        private readonly VulkanBuffer _upload;
        internal readonly VulkanImage Image;
        private readonly int _width, _height, _tileWidth, _tileHeight;
        private readonly uint _layers;
        private Vector2 _centre = new(-1f);
        private Vector2? _rightCentre;

        internal EyeRateMap(VulkanContext context, int width, int height, Extent2D tile, uint layers)
        {
            _context = context;
            _layers = layers;
            _width = width; _height = height;
            _tileWidth = (int)tile.Width; _tileHeight = (int)tile.Height;
            uint columns = (uint)((width + _tileWidth - 1) / _tileWidth);
            uint rows = (uint)((height + _tileHeight - 1) / _tileHeight);
            _upload = new VulkanBuffer(context, (ulong)columns * rows * layers, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            try
            {
                Image = new VulkanImage(context, columns, rows, Format.R8Uint,
                    ImageUsageFlags.TransferDstBit | ImageUsageFlags.FragmentShadingRateAttachmentBitKhr,
                    ImageAspectFlags.ColorBit, layers: layers);
            }
            catch { _upload.Dispose(); throw; }
        }

        private Vector2 Centre(Vector2 gaze) => new(
            QuantizeXrGaze(gaze.X, _width, _tileWidth),
            QuantizeXrGaze(gaze.Y, _height, _tileHeight));

        internal bool Fill(Vector2 gaze, Vector2? right)
        {
            // Half-tile quantization lets a slot reuse its last map for steady
            // gaze. The nearest point of each tile sets its radial tier.
            Vector2 centre = Centre(gaze);
            Vector2? other = right.HasValue ? Centre(right.Value) : null;
            if (centre == _centre && other == _rightCentre) return false;
            _centre = centre;
            _rightCentre = other;
            byte* output = (byte*)_upload.Mapped;
            FillLayer(centre, output, false);
            if (other.HasValue)
            {
                if (_layers == 2) output += Image.Width * Image.Height;
                FillLayer(other.Value, output, _layers == 1);
            }
            return true;
        }

        private void FillLayer(Vector2 centre, byte* output, bool merge)
        {
            float gx = centre.X, gy = centre.Y;
            float scale = 1f / Math.Min(_width, _height);
            int columns = (int)Image.Width, rows = (int)Image.Height;
            Span<float> dx = columns <= 1024 ? stackalloc float[columns] : new float[columns];
            Span<float> dxSquared = columns <= 1024 ? stackalloc float[columns] : new float[columns];
            for (int x = 0; x < columns; x++)
            {
                int left = x * _tileWidth;
                float d = DistanceToTile(gx, left, Math.Min(_width, left + _tileWidth)) * scale;
                dx[x] = d;
                dxSquared[x] = d * d;
            }
            for (int y = 0; y < rows; y++)
            {
                int top = y * _tileHeight;
                float dy = DistanceToTile(gy, top, Math.Min(_height, top + _tileHeight)) * scale;
                float dySquared = dy * dy;
                for (int x = 0; x < columns; x++)
                {
                    float radial = dxSquared[x] + dySquared;
                    // Coarsen along the direction around the ring first, keeping
                    // the radial gradient at higher resolution.
                    byte rate = radial <= .15f * .15f ? (byte)0
                        : radial <= .23f * .23f ? (dx[x] >= dy ? (byte)1 : (byte)4)
                        : radial <= .32f * .32f ? (byte)5
                        : radial <= XrOuterRingRadius * XrOuterRingRadius ? (dx[x] >= dy ? (byte)6 : (byte)9)
                        : (byte)10;
                    // Without layered attachments use the finer rate on each
                    // axis, protecting both eyes even for opposing gradients.
                    if (merge) rate = (byte)(Math.Min(*output & 12, rate & 12) | Math.Min(*output & 3, rate & 3));
                    *output++ = rate;
                }
            }
        }

        private static float DistanceToTile(float position, int low, int high) =>
            Math.Max(0, Math.Max(low - position, position - high));

        internal int RateMask()
        {
            int mask = 0;
            foreach (byte value in new ReadOnlySpan<byte>((void*)_upload.Mapped, (int)_upload.Size))
                mask |= 1 << value;
            return mask;
        }

        internal void Upload(CommandBuffer command)
        {
            const PipelineStageFlags2 rateStage = PipelineStageFlags2.FragmentShadingRateAttachmentBitKhr;
            const AccessFlags2 rateRead = AccessFlags2.FragmentShadingRateAttachmentReadBitKhr;
            var barrier = new ImageMemoryBarrier2
            {
                SType = StructureType.ImageMemoryBarrier2,
                SrcStageMask = Image.Layout == ImageLayout.Undefined ? PipelineStageFlags2.None : rateStage,
                SrcAccessMask = Image.Layout == ImageLayout.Undefined ? AccessFlags2.None : rateRead,
                DstStageMask = PipelineStageFlags2.CopyBit,
                DstAccessMask = AccessFlags2.TransferWriteBit,
                OldLayout = Image.Layout,
                NewLayout = ImageLayout.TransferDstOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = Image.Handle,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, _layers),
            };
            var dependency = new DependencyInfo
            {
                SType = StructureType.DependencyInfo, ImageMemoryBarrierCount = 1, PImageMemoryBarriers = &barrier,
            };
            _context.Api.CmdPipelineBarrier2(command, &dependency);
            var copy = new BufferImageCopy
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, _layers),
                ImageExtent = new Extent3D(Image.Width, Image.Height, 1),
            };
            _context.Api.CmdCopyBufferToImage(command, _upload.Handle, Image.Handle, ImageLayout.TransferDstOptimal, 1, &copy);
            barrier.SrcStageMask = PipelineStageFlags2.CopyBit;
            barrier.SrcAccessMask = AccessFlags2.TransferWriteBit;
            barrier.DstStageMask = rateStage;
            barrier.DstAccessMask = rateRead;
            barrier.OldLayout = ImageLayout.TransferDstOptimal;
            barrier.NewLayout = ImageLayout.FragmentShadingRateAttachmentOptimalKhr;
            _context.Api.CmdPipelineBarrier2(command, &dependency);
            Image.Layout = barrier.NewLayout;
        }

        public void Dispose()
        {
            Image.Dispose();
            _upload.Dispose();
        }
    }
}
