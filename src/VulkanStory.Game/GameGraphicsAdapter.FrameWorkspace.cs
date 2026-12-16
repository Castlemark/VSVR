using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.AmbientOcclusion;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    internal sealed class FrameWorkspace
    {
        internal int Width, Height;
        internal bool Ssao;
        internal ulong OwnedBytes;
        private ulong baseBytes, oitBytes, temporalBytes;
        private int historyEyes, primaryLayers;
        private (int Width, int Height) sdkDisplay;
        private bool desktop;
        internal ulong? GtaoBytes;
        internal List<FrameBufferRef>? Targets;

        internal ulong Reserve(bool oit) => Outstanding(checked(baseBytes + (oit ? oitBytes : 0) + temporalBytes), OwnedBytes);

        internal void Plan(int width, int height, bool ssao, int stereoEyes, bool taa,
            Func<int, int, Format, int, ulong> estimate, (int Width, int Height) display = default)
        {
            int eyes = taa ? stereoEyes : 0;
            int layers = stereoEyes == 2 ? 2 : 1;
            if (width == Width && height == Height && ssao == Ssao && eyes == historyEyes &&
                desktop == (stereoEyes == 0) && primaryLayers == layers && sdkDisplay == display) return;
            var requirements = new Dictionary<(int Width, int Height, Format Format, int Layers), ulong>();
            ulong Image(int w, int h, Format format, int layers = 1)
            {
                var key = (Math.Max(1, w), Math.Max(1, h), format, layers);
                if (!requirements.TryGetValue(key, out ulong bytes))
                    requirements.Add(key, bytes = estimate(key.Item1, key.Item2, format, layers));
                return bytes;
            }

            ulong unorm = Image(width, height, Format.R8G8B8A8Unorm);
            ulong half = Image(width, height, Format.R16G16B16A16Sfloat);
            ulong sceneHalf = Image(width, height, Format.R16G16B16A16Sfloat, layers);
            ulong primary = checked(2 * Image(width, height, Format.R8G8B8A8Unorm, layers) +
                Image(width, height, Format.D32Sfloat, layers) + (ssao ? 2 * sceneHalf : 0));
            ulong transparent = checked(half + unorm + Image(width, height, Format.R16Sfloat));
            ulong liquidDepth = Image(width / 4, height / 4, Format.D32Sfloat, stereoEyes == 0 ? 1 : 2);
            ulong ssaoTargets = ssao ? checked(3 * Image(width / 2, height / 2, Format.R8G8B8A8Unorm)) : 0;
            ulong motion = stereoEyes == 0 ? checked(3 * half + Image(width, height, Format.D32Sfloat)) : 0;
            baseBytes = checked(primary + transparent + liquidDepth + ssaoTargets + motion);
            oitBytes = checked(unorm + Image(width, height, Format.R16G16B16A16Sfloat, 3));
            // Primary motion, quad motion/depth and sharpen are per raster set.
            // Only the two ping-pong history targets belong to each eye.
            temporalBytes = eyes == 0 ? 0 : checked(sceneHalf + 2 * half + Image(width, height, Format.D32Sfloat) +
                2UL * (ulong)eyes * (half + unorm + Image(width, height, Format.R32Sfloat)));
            if (display != default)
            {
                // Replace the UNORM primary with HDR, then reserve raw and quad
                // motion, the composite and independent single-layer SDK images.
                ulong depth = Image(width, height, Format.D32Sfloat);
                ulong input = layers == 2 ? checked(half + depth) : 0;
                ulong output = Image(display.Width, display.Height, Format.R16G16B16A16Sfloat);
                temporalBytes = checked(2 * sceneHalf - Image(width, height, Format.R8G8B8A8Unorm, layers) +
                    half + depth + Image(display.Width, display.Height, Format.R8G8B8A8Unorm) +
                    Image(display.Width, display.Height, Format.D32Sfloat) + (ulong)layers * (input + half + output));
            }
            sdkDisplay = display;
            historyEyes = eyes;
            primaryLayers = layers;
            desktop = stereoEyes == 0;
            Width = width;
            Height = height;
            Ssao = ssao;
            GtaoBytes = null;
        }

        internal void CreditTargets(IReadOnlyList<FrameBufferRef>? targets, FrameBufferRef?[] rightHistory,
            int desktopMotion, Func<int, ulong> allocation, int reveal = 0, int accumulation = 0,
            EyeTargets? first = null, EyeTargets? second = null)
        {
            var textures = new HashSet<int>();
            ulong owned = 0;
            if (Live(PrimaryIndex) is { } primary)
            {
                int limit = desktop ? 4 : (Ssao ? 4 : 2) + (historyEyes > 0 || sdkDisplay != default ? 1 : 0);
                for (int attachment = 0; attachment < Math.Min(limit, primary.ColorTextureIds.Length); attachment++)
                    if (attachment != desktopMotion) Credit(primary.ColorTextureIds[attachment]);
                Credit(primary.DepthTextureId);
            }
            if (Live((int)EnumFrameBuffer.Transparent) is { } transparent)
                foreach (int texture in transparent.ColorTextureIds.Take(3)) Credit(texture);
            if (Live((int)EnumFrameBuffer.LiquidDepth) is { } liquid) Credit(liquid.DepthTextureId);
            foreach (int index in new[] { NativeSsaoTargetIndex, NativeSsaoBlurVerticalIndex, NativeSsaoBlurHorizontalIndex })
                if (Live(index) is { ColorTextureIds.Length: > 0 } target) Credit(target.ColorTextureIds[0]);
            if (desktop && Live(SdkMotionIndex) is { ColorTextureIds.Length: > 0 } sdkMotion) Credit(sdkMotion.ColorTextureIds[0]);
            if ((desktop || historyEyes > 0 || sdkDisplay != default) && Live(QuadMotionIndex) is { ColorTextureIds.Length: > 0 } quadMotion)
            { Credit(quadMotion.ColorTextureIds[0]); Credit(quadMotion.DepthTextureId); }
            if (sdkDisplay != default)
            {
                CreditImage(Live(UpscaledSceneIndex));
                CreditEye(first);
                CreditEye(second);
            }
            if (historyEyes > 0)
            {
                CreditColors(Live(TaaHistoryIndexA));
                CreditColors(Live(TaaHistoryIndexB));
                CreditColors(Live(TaaSharpenIndex));
                if (historyEyes == 2)
                    foreach (var target in rightHistory) CreditColors(target);
            }
            Credit(reveal);
            Credit(accumulation);
            OwnedBytes = owned;

            void CreditEye(EyeTargets? eye)
            {
                CreditImage(eye?.Input);
                CreditImage(eye?.Motion);
                CreditImage(eye?.Output);
            }

            void CreditImage(FrameBufferRef? target)
            {
                if (target is not { Disposed: false }) return;
                CreditColors(target);
                Credit(target.DepthTextureId);
            }

            FrameBufferRef? Live(int index) => targets != null && index >= 0 && index < targets.Count &&
                targets[index] is { Disposed: false } target ? target : null;

            void CreditColors(FrameBufferRef? target)
            {
                if (target is { Disposed: false })
                    foreach (int texture in target.ColorTextureIds) Credit(texture);
            }

            void Credit(int texture)
            {
                if (texture > 0 && textures.Add(texture))
                    owned = checked(owned + allocation(texture));
            }
        }
    }

    private readonly FrameWorkspace[] frameWorkspaces = [new(), new()];
    private int xrWorkspaceCount;
    internal readonly record struct EyeRenderPlan((int Width, int Height) Display, (int Width, int Height) Raster)
    {
        internal (int Width, int Height) Liquid => (Math.Max(1, Raster.Width / 4), Math.Max(1, Raster.Height / 4));
    }

    private readonly EyeRenderPlan[] eyePlans = new EyeRenderPlan[2];
    internal EyeRenderPlan EyePlan(int eye) => eyePlans[eye];

    private EyeRenderPlan PlanEye(int eye, (int Width, int Height) display)
    {
        if (StereoUpscaler is { } pair)
        {
            var plan = pair.Plan(eye);
            return new(display, (plan.RenderWidth, plan.RenderHeight));
        }
        if (StereoReconstructionQuality == null) return new(display, display);
        int Reduced(int size) => Math.Max(1, StereoReconstructionQuality == "quality" ? (size * 2 + 1) / 3 : size / 2);
        return new(display, (Reduced(display.Width), Reduced(display.Height)));
    }

    private void ReserveStereoFrameWorkspace(VulkanDevice renderer, (int Width, int Height) left,
        (int Width, int Height) right)
    {
        eyePlans[0] = PlanEye(0, left);
        eyePlans[1] = PlanEye(1, right);
        xrWorkspaceCount = eyePlans[0] == eyePlans[1] ? 1 : 2;
        left = eyePlans[0].Raster;
        right = eyePlans[1].Raster;
        UpdateCommonFrameWorkspaceReserve(renderer, left.Width, left.Height, replacingTargets: true);
        if (xrWorkspaceCount == 2)
            UpdateCommonFrameWorkspaceReserve(renderer, right.Width, right.Height, replacingTargets: true, slot: 1);
        PublishCachedTaaWorkspaceReserve(renderer);
    }

    // The native TAA promise also needs the scene that feeds it. SR can shrink
    // this cohort independently of the display-sized post targets and shadows.
    private void UpdateCommonFrameWorkspaceReserve(VulkanDevice renderer, int width, int height,
        bool replacingTargets, int slot = 0)
    {
        FrameWorkspace workspace = frameWorkspaces[slot];
        var settings = RequireFramebufferHost().Settings();
        int stereoEyes = xrWorkspaceCount switch { 1 => 2, 2 => 1, _ => 0 };
        workspace.Plan(width, height, settings.SsaoQuality > 0, stereoEyes,
            settings.TaaRequested && !taaDisabled && StereoUpscaler == null, renderer.EstimateTextureImageAllocationBytes,
            StereoUpscaler == null ? default : EyePlan(slot).Display);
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
        return workspace.Reserve(!oitDisabled);
    }

    private ulong StereoFrameWorkspaceReserveBytes(VulkanDevice renderer)
    {
        ulong reserve = 0;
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
        var targets = xrWorkspaceCount == 0 ? allocatedFramebuffers : workspace.Targets;
        ref OitTargets oit = ref oitTargets[slot];
        bool liveOit = targets?.ElementAtOrDefault((int)EnumFrameBuffer.Transparent) is { Disposed: false } transparent &&
            ReferenceEquals(oit.Transparent, transparent);
        workspace.CreditTargets(targets, sharedRasterRightHistory, xrWorkspaceCount == 0 ? FrameState.MotionAttachment : -1,
            renderer.TextureAllocationBytes, liveOit ? oit.Reveal : 0, liveOit ? oit.Accumulation : 0,
            reconstructionTargets[slot], xrWorkspaceCount == 1 ? reconstructionTargets[1] : null);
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
