using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.AmbientOcclusion;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private sealed class FrameWorkspace
    {
        internal int Width, Height;
        internal bool Ssao;
        internal ulong BaseBytes, OitBytes, OwnedBytes;
        internal ulong? GtaoBytes;
        internal List<FrameBufferRef>? Targets;
    }

    private readonly FrameWorkspace[] frameWorkspaces = [new(), new()];
    private readonly ulong[] stereoTaaSampleReserve = new ulong[2];
    private int xrWorkspaceCount;

    private void ReserveStereoFrameWorkspace(VulkanDevice renderer, (int Width, int Height) left,
        (int Width, int Height) right)
    {
        xrWorkspaceCount = left == right ? 1 : 2;
        UpdateCommonFrameWorkspaceReserve(renderer, left.Width, left.Height, replacingTargets: true);
        if (xrWorkspaceCount == 2)
            UpdateCommonFrameWorkspaceReserve(renderer, right.Width, right.Height, replacingTargets: true, slot: 1);
        bool taa = RequireFramebufferHost().Settings().TaaRequested;
        stereoTaaSampleReserve[0] = taa ? EstimateSamples(left) : 0;
        stereoTaaSampleReserve[1] = !taa ? 0 : left == right ? stereoTaaSampleReserve[0] : EstimateSamples(right);
        PublishCachedTaaWorkspaceReserve(renderer);

        ulong EstimateSamples((int Width, int Height) extent)
        {
            ulong Image(Format format) => renderer.EstimateColorImageAllocationBytes(extent.Width, extent.Height, format);
            return checked(14 * Image(Format.R16G16B16A16Sfloat) + 14 * Image(Format.R8G8B8A8Unorm) +
                2 * Image(Format.R32Sfloat) + 2 * Image(Format.R8Unorm));
        }
    }

    // The native TAA promise also needs the scene that feeds it. SR can shrink
    // this cohort independently of the display-sized post targets and shadows.
    private void UpdateCommonFrameWorkspaceReserve(VulkanDevice renderer, int width, int height,
        bool replacingTargets, int slot = 0)
    {
        FrameWorkspace workspace = frameWorkspaces[slot];
        bool ssao = RequireFramebufferHost().Settings().SsaoQuality > 0;
        if (width != workspace.Width || height != workspace.Height || ssao != workspace.Ssao)
        {
            var requirements = new Dictionary<(int Width, int Height, Format Format, int Layers), ulong>();
            ulong Image(int w, int h, Format format, int layers = 1)
            {
                var key = (Math.Max(1, w), Math.Max(1, h), format, layers);
                if (!requirements.TryGetValue(key, out ulong bytes))
                    requirements.Add(key, bytes = renderer.EstimateTextureImageAllocationBytes(
                        key.Item1, key.Item2, format, layers));
                return bytes;
            }

            ulong unorm = Image(width, height, Format.R8G8B8A8Unorm);
            ulong half = Image(width, height, Format.R16G16B16A16Sfloat);
            // Primary: native colour/glow/depth, plus its optional G-buffer.
            // Motion belongs exclusively to the existing TAA workspace claim.
            ulong primary = checked(2 * unorm + Image(width, height, Format.D32Sfloat) + (ssao ? 2 * half : 0));
            // Transparent still owns its original accumulation allocation after
            // OIT replaces attachment zero. Its private bin images are separate.
            ulong transparent = checked(half + unorm + Image(width, height, Format.R16Sfloat));
            ulong liquidDepth = Image(width / 4, height / 4, Format.D32Sfloat);
            ulong ssaoTargets = ssao ? checked(3 * Image(width / 2, height / 2, Format.R8G8B8A8Unorm)) : 0;
            // Desktop can also need the SDK motion resolve and quad-motion
            // color/depth targets. The XR raster path has no motion producers.
            ulong motion = xrWorkspaceCount == 0 ? checked(3 * half + Image(width, height, Format.D32Sfloat)) : 0;
            workspace.BaseBytes = checked(primary + transparent + liquidDepth + ssaoTargets + motion);
            workspace.OitBytes = checked(unorm + Image(width, height, Format.R16G16B16A16Sfloat, 3));
            workspace.Width = width;
            workspace.Height = height;
            workspace.Ssao = ssao;
            workspace.GtaoBytes = null;
        }
        if (replacingTargets)
        {
            workspace.OwnedBytes = 0;
            workspace.Targets = null;
        }
        else CreditCommonFrameWorkspace(renderer, slot);
    }

    private static ulong Outstanding(ulong expected, ulong owned) => expected > owned ? expected - owned : 0;

    private ulong CommonFrameWorkspaceReserveBytes(int slot)
    {
        FrameWorkspace workspace = frameWorkspaces[slot];
        return Outstanding(checked(workspace.BaseBytes + (oitDisabled ? 0 : workspace.OitBytes)), workspace.OwnedBytes);
    }

    private ulong StereoFrameWorkspaceReserveBytes(VulkanDevice renderer)
    {
        ulong reserve = 0;
        if (reserveStereoTaaSamples && postSettings?.EffectiveTaa == true)
            for (int eye = 0; eye < stereoTaaWindows.Length; eye++)
                reserve = checked(reserve + Outstanding(stereoTaaSampleReserve[eye], stereoTaaWindows[eye].OwnedBytes));
        bool possibleAo = CanReserveGtaoWorkspace(frameWorkspaces[0].Ssao);
        for (int slot = 0; slot < xrWorkspaceCount; slot++)
        {
            FrameWorkspace workspace = frameWorkspaces[slot];
            reserve = checked(reserve + CommonFrameWorkspaceReserveBytes(slot));
            if (!possibleAo) continue;
            ulong expected = workspace.GtaoBytes ??=
                GtaoRenderer.EstimateWorkspaceAllocationBytes(renderer, workspace.Width, workspace.Height);
            reserve = checked(reserve + Outstanding(expected, ambientOcclusionByExtent[slot]?.WorkspaceAllocationBytes ?? 0));
        }
        return reserve;
    }

    private void CreditCommonFrameWorkspace(VulkanDevice renderer, int slot)
    {
        FrameWorkspace workspace = frameWorkspaces[slot];
        var textures = new HashSet<int>();
        ulong owned = 0;
        FrameBufferRef? transparent = null;
        if ((xrWorkspaceCount == 0 ? allocatedFramebuffers : workspace.Targets) is { } targets)
        {
            if (Live(PrimaryIndex) is { } primary)
            {
                for (int attachment = 0; attachment < Math.Min(4, primary.ColorTextureIds.Length); attachment++)
                    if (xrWorkspaceCount != 0 || attachment != FrameState.MotionAttachment) Credit(primary.ColorTextureIds[attachment]);
                Credit(primary.DepthTextureId);
            }
            transparent = Live((int)EnumFrameBuffer.Transparent);
            if (transparent != null)
                foreach (int texture in transparent.ColorTextureIds.Take(3)) Credit(texture);
            if (Live((int)EnumFrameBuffer.LiquidDepth) is { } liquid) Credit(liquid.DepthTextureId);
            foreach (int index in new[] { NativeSsaoTargetIndex, NativeSsaoBlurVerticalIndex, NativeSsaoBlurHorizontalIndex })
                if (Live(index) is { ColorTextureIds.Length: > 0 } target) Credit(target.ColorTextureIds[0]);
            if (Live(SdkMotionIndex) is { ColorTextureIds.Length: > 0 } sdkMotion) Credit(sdkMotion.ColorTextureIds[0]);
            if (Live(QuadMotionIndex) is { ColorTextureIds.Length: > 0 } quadMotion)
            { Credit(quadMotion.ColorTextureIds[0]); Credit(quadMotion.DepthTextureId); }

            FrameBufferRef? Live(int index) => index >= 0 && index < targets.Count &&
                targets[index] is { Disposed: false } target ? target : null;
        }
        ref OitTargets oit = ref oitTargets[slot];
        if (transparent != null && ReferenceEquals(oit.Transparent, transparent))
        {
            Credit(oit.Reveal);
            Credit(oit.Accumulation);
        }
        workspace.OwnedBytes = owned;

        void Credit(int texture)
        {
            if (texture > 0 && textures.Add(texture))
                owned = checked(owned + renderer.TextureAllocationBytes(texture));
        }
    }

    // OIT creates/retires its private images after public target publication.
    // Refresh that ownership without querying prospective image requirements.
    private void RefreshCommonFrameWorkspaceOwnership()
    {
        if (!routingEnabled()) return;
        VulkanDevice renderer = RequireLifecycleDevice();
        for (int slot = 0; slot < Math.Max(1, xrWorkspaceCount); slot++)
            CreditCommonFrameWorkspace(renderer, slot);
        PublishCachedTaaWorkspaceReserve(renderer);
    }
}
