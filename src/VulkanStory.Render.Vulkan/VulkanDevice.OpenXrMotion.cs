using Silk.NET.Vulkan;
using VulkanStory.Render.Vulkan.Core;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Render.Vulkan;

public sealed unsafe partial class VulkanDevice
{
    private sealed class EyeMotion
    {
        internal int Scene, Output, PreviousDepth;
        internal ulong Frame;
        internal uint Generation;
    }

    private readonly EyeMotion[] xrMotion = [new(), new()];
    private readonly Dictionary<ulong, VulkanTexture> openXrMotionImages = [];
    private int xrMotionProgram;
    private bool reportedMotionFailure;

    internal void CaptureOpenXrMotion(int eye, int scene, bool motionValid)
    {
        if (eye < 0 || eye != directEye || OpenXr is not OpenXrRuntime xr || xr.MotionImage(eye).Handle == 0) return;
        xrMotion[eye].Scene = motionValid && xr.Depth.Valid(eye, xr.SessionGeneration) &&
            IsEyeMotionSource(eye, scene) ? scene : 0;
    }

    private bool IsEyeMotionSource(int eye, int scene) =>
        (uint)eye < 2 && _textures.Get(scene) is { Format: Format.R16G16B16A16Sfloat,
            Samples: SampleCountFlags.Count1Bit } texture &&
        (texture.Layers == 1 || texture is { StereoPrimary: true, Layers: 2 } &&
            texture.SamplingLayer == (uint)eye);

    private void FinishOpenXrMotion(OpenXrRuntime xr, int eye, PanelDepth depth)
    {
        var state = xrMotion[eye];
        var source = _textures.Get(depth.Depth)!;
        try
        {
            if (state.PreviousDepth == 0)
                state.PreviousDepth = _textures.Create(source.Width, source.Height, Format.D32Sfloat);
            if (state.Scene != 0 && xr.Depth.PreviousStereoDepth && state.Generation == xr.SessionGeneration &&
                state.Frame + 1 == LatencyFrameId)
            {
                if (state.Output == 0)
                    state.Output = CreateUpscaleTexture((int)source.Width, (int)source.Height,
                        Format.R16G16B16A16Sfloat, true);
                if (ConvertOpenXrMotion(eye, state.Scene, depth.Depth, state.PreviousDepth,
                    depth.HasPanels ? depth.ReciprocalDistance : 0, state.Output))
                {
                    var image = xr.MotionImage(eye);
                    if (!openXrMotionImages.TryGetValue(image.Handle, out var target))
                    {
                        target = new VulkanTexture(_context)
                        {
                            BorrowedImage = true, Image = image, Width = source.Width, Height = source.Height,
                            Format = Format.R16G16B16A16Sfloat, Aspect = ImageAspectFlags.ColorBit,
                            Layers = 1, MipLevels = 1,
                            Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.ColorAttachmentBit
                        };
                        openXrMotionImages.Add(image.Handle, target);
                    }
                    target.Sync.Reset(PipelineStageFlags2.AllCommandsBit);
                    CopyMotionSurface(_textures.Get(state.Output)!, target, ResourceUsage.ColorWrite);
                    xr.Depth.RecordMotion(eye);
                }
            }
            CopyMotionSurface(source, _textures.Get(state.PreviousDepth)!, ResourceUsage.DepthWrite);
            state.Frame = LatencyFrameId;
            state.Generation = xr.SessionGeneration;
        }
        catch (InvalidOperationException error)
        {
            xr.Depth.InvalidateMotion(eye);
            if (!reportedMotionFailure)
                Console.WriteLine("[VulkanStory] XR motion unavailable: " + error.Message);
            reportedMotionFailure = true;
        }
    }

    private void CopyMotionSurface(VulkanTexture source, VulkanTexture target, ResourceUsage final)
    {
        _textures.Require(_barriers, Commands, source, ResourceUsage.TransferSrc);
        _textures.Require(_barriers, Commands, target, ResourceUsage.TransferDst);
        _barriers.Flush(Commands);
        ImageCopy region = new()
        {
            SrcSubresource = new(source.Aspect, 0, 0, 1),
            DstSubresource = new(target.Aspect, 0, 0, 1),
            Extent = new(source.Width, source.Height, 1)
        };
        _context.Api.CmdCopyImage(Commands, source.Image, ImageLayout.TransferSrcOptimal,
            target.Image, ImageLayout.TransferDstOptimal, 1, &region);
        _textures.Require(_barriers, Commands, target, final);
        _barriers.Flush(Commands);
    }

    // EXT_frame_synthesis and FB_space_warp both consume CurrNDC - PrevNDC.xyz.
    // Scene RG is previous minus current in bottom-first render pixels, not display pixels.
    internal bool ConvertOpenXrMotion(int eye, int scene, int current, int previous, int panels, int output)
    {
        // RecordComputePass binds SamplingLayer as a 2D view. Recheck it at dispatch.
        if (!IsEyeMotionSource(eye, scene)) return false;
        if (xrMotionProgram == 0)
            xrMotionProgram = CreateComputeProgram("""
                #version 450
                layout(local_size_x=8,local_size_y=8) in;
                layout(set=0,binding=0) uniform sampler2D scene;
                layout(set=0,binding=1) uniform sampler2D currentDepth;
                layout(set=0,binding=2) uniform sampler2D previousDepth;
                layout(set=0,binding=3) uniform sampler2D overlay;
                layout(set=0,binding=4,rgba16f) writeonly uniform image2D vectors;
                layout(constant_id=0) const uint hasPanels = 0u;
                void main() {
                    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
                    ivec2 size = imageSize(vectors);
                    if (any(greaterThanEqual(p,size))) return;
                    vec2 uv = (vec2(p)+0.5)/vec2(size);
                    vec4 m = textureLod(scene,vec2(uv.x,1.0-uv.y),0.0);
                    float z = texelFetch(currentDepth,p,0).r;
                    vec3 delta = vec3(0);
                    if (m.a > 0.0 && abs(m.a-z) <= max(2e-4,8e-4*z) &&
                        !any(isnan(m.xy)) && !any(isinf(m.xy)) &&
                        (hasPanels == 0u || texelFetch(overlay,p,0).r <= 0.0)) {
                        delta.xy = m.xy * vec2(-2.0,2.0) / vec2(textureSize(scene,0));
                        vec2 prior = uv - 0.5*delta.xy;
                        if (all(greaterThanEqual(prior,vec2(0))) && all(lessThan(prior,vec2(1))))
                            delta.z = z - textureLod(previousDepth,prior,0.0).r;
                    }
                    imageStore(vectors,p,vec4(delta,0));
                }
                """, "xr-motion", [new(0, ComputeSlotKind.Sampled), new(1, ComputeSlotKind.Sampled),
                    new(2, ComputeSlotKind.Sampled), new(3, ComputeSlotKind.Sampled), new(4, ComputeSlotKind.Storage)]);
        return xrMotionProgram != 0 && RecordComputePass(new ComputePassDeclaration
        {
            Name = "XR/Motion", ProgramId = xrMotionProgram, Specialization = [panels == 0 ? 0u : 1u],
            Bindings = [new(0, scene, ComputeAccess.Sampled), new(1, current, ComputeAccess.Sampled),
                new(2, previous, ComputeAccess.Sampled), new(3, panels == 0 ? current : panels, ComputeAccess.Sampled),
                new(4, output, ComputeAccess.StorageWrite)],
            Dispatches = [ComputeDispatch.Covering(4)]
        });
    }
}
