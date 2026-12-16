using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class StereoWorkspaceTests
{
    [Fact]
    public void StereoDiagnosticsKeepTheSavedRequestAndIsolateSimulatedFaults()
    {
        var settings = new RendererSettings { Upscaler = "dlss", UpscalerQuality = "balanced" };
        GameRenderSession.StereoRequest? Select(string? trial, string? fault) =>
            GameRenderSession.StereoRequest.Select(settings, (1440, 1600), (1536, 1472), trial, "performance", fault);
        Assert.Null(Select(null, "simulated-native"));
        Assert.Null(Select(null, "upscaler-unavailable"));
        Assert.True(Select("xess", null) is { Provider: "xess", Quality: "performance" });
        Assert.True(Select(null, "vendor-right-failure") is { Provider: "dlss", Quality: "balanced" });
        Assert.False(StereoUpscalerPair.Qualified("unknown"));
    }

    [Theory]
    [InlineData("dlss")]
    [InlineData("fsr3")]
    [InlineData("fsr4")]
    [InlineData("xess")]
    public void StereoFollowsImageQualityWithoutActivatingDesktopProvider(string provider)
    {
        var state = new RendererSettingsState(new() { Upscaler = provider, FrameGeneration = "fsr3" })
            { StereoRendering = true };
        foreach (var (quality, _) in VulkanStory.Settings.RendererChoices.Get("UpscalerQuality", provider == "xess"))
        {
            state.Apply(state.Settings with { UpscalerQuality = quality });
            var plan = GameRenderSession.StereoRequest.Select(state.Settings, (1440, 1600), (1536, 1472), null, "quality", null);
            Assert.True(plan.HasValue);
            Assert.Equal((provider, quality), (plan.Value.Provider, plan.Value.Quality));
            Assert.True(StereoUpscalerPair.Qualified(plan.Value.Provider));
            Assert.Equal("off", state.EffectiveUpscaler);
            Assert.Equal("fsr3", state.Settings.FrameGeneration);
        }
        state.Apply(state.Settings with { Upscaler = "off" });
        Assert.Null(GameRenderSession.StereoRequest.Select(state.Settings, (1440, 1600), (1536, 1472), null, "quality", null));
    }

    // Model an allocator with tightly packed images at a 1024-square eye size.
    private const ulong MiB = 1024 * 1024;
    private static ulong Image(int width, int height, Format format, int layers) =>
        checked((ulong)width * (ulong)height * (ulong)layers * (format switch
        {
            Format.R16G16B16A16Sfloat => 8UL,
            Format.R16Sfloat => 2UL,
            Format.R8G8B8A8Unorm or Format.D32Sfloat or Format.R32Sfloat => 4UL,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        }));

    [Fact]
    public void EqualEyesShareRasterImagesButKeepTwoHistoryPairs()
    {
        var workspace = new GameGraphicsAdapter.FrameWorkspace();
        workspace.Plan(1024, 1024, ssao: false, stereoEyes: 2, taa: false, Image);
        ulong spatial = workspace.Reserve(oit: true);
        workspace.Plan(1024, 1024, ssao: false, stereoEyes: 2, taa: true, Image);

        // Four 16 MiB histories, two motion layers, 12 MiB quad motion and 8 MiB sharpen.
        Assert.Equal(100 * MiB, workspace.Reserve(oit: true) - spatial);
    }

    [Fact]
    public void SharedSdkWorkspaceKeepsBothOutputsAndDropsTheirCreditsOnNativeFallback()
    {
        var workspace = new GameGraphicsAdapter.FrameWorkspace();
        workspace.Plan(1024, 1024, false, 2, false, Image);
        ulong native = workspace.Reserve(false);
        workspace.Plan(1024, 1024, false, 2, false, Image, (2048, 2048));
        // HDR upgrade and motion (24), quad motion (12), composite (32),
        // two independent color/depth, prepared motion and output sets (52 each).
        Assert.Equal(native + 172 * MiB, workspace.Reserve(false));
        var left = new GameGraphicsAdapter.EyeTargets(null, new() { ColorTextureIds = [1] }, new() { ColorTextureIds = [2] });
        var right = new GameGraphicsAdapter.EyeTargets(null, new() { ColorTextureIds = [3] }, new() { ColorTextureIds = [4] });
        workspace.CreditTargets([], [], -1, id => (id % 2 == 0 ? 32UL : 8UL) * MiB, first: left, second: right);
        Assert.Equal(native + 92 * MiB, workspace.Reserve(false));
        workspace.Plan(1024, 1024, false, 2, false, Image);
        workspace.CreditTargets([], [], -1, _ => throw new InvalidOperationException(), first: left, second: right);
        Assert.Equal(native, workspace.Reserve(false));
    }

    [Fact]
    public void UnequalEyesDropTemporalClaimsAndCreditsTogetherOnFallback()
    {
        var left = new GameGraphicsAdapter.FrameWorkspace();
        var right = new GameGraphicsAdapter.FrameWorkspace();
        left.Plan(1024, 1024, false, 2, true, Image);
        left.Plan(1024, 1024, false, 1, true, Image);
        right.Plan(512, 1024, false, 1, true, Image);
        // Liquid depth is layered even with split primary targets.
        Assert.Equal(86 * MiB + MiB / 2, left.Reserve(false));
        Assert.Equal(43 * MiB + MiB / 4, right.Reserve(false));

        var targets = new FrameBufferRef[28];
        targets[(int)EnumFrameBuffer.Primary] = new() { ColorTextureIds = [1, 0, 2] };
        targets[GameGraphicsAdapter.QuadMotionIndex] = new() { ColorTextureIds = [3], DepthTextureId = 4 };
        right.CreditTargets(targets, [], -1, id => id is 1 or 4 ? 2 * MiB : 4 * MiB);
        Assert.Equal(31 * MiB + MiB / 4, right.Reserve(false));
        right.Plan(512, 1024, false, 1, false, Image);
        right.CreditTargets(targets, [], -1, id => id is 1 or 4 ? 2 * MiB : 4 * MiB);
        Assert.Equal(11 * MiB + MiB / 4, right.Reserve(false));
    }

    [Fact]
    public void SharedRasterCreditsBothLiveHistoryPairsAndMotionAfterTheGBuffer()
    {
        var workspace = new GameGraphicsAdapter.FrameWorkspace();
        workspace.Plan(1024, 1024, ssao: true, stereoEyes: 2, taa: true, Image);
        ulong planned = workspace.Reserve(oit: false);
        var targets = new FrameBufferRef[28];
        targets[(int)EnumFrameBuffer.Primary] = new() { ColorTextureIds = [0, 0, 0, 0, 1] };
        targets[GameGraphicsAdapter.QuadMotionIndex] = new() { ColorTextureIds = [2], DepthTextureId = 3 };
        targets[GameGraphicsAdapter.TaaSharpenIndex] = new() { ColorTextureIds = [4] };
        targets[GameGraphicsAdapter.TaaHistoryIndexA] = History(5);
        targets[GameGraphicsAdapter.TaaHistoryIndexB] = History(8);
        workspace.CreditTargets(targets, [History(11), History(14)], -1, id =>
            id is 1 or 2 or 4 or 5 or 8 or 11 or 14 ? 8 * MiB : 4 * MiB);
        Assert.Equal(92 * MiB, planned - workspace.Reserve(oit: false));

        static FrameBufferRef History(int id) => new() { ColorTextureIds = [id, id + 1, id + 2] };
    }
}
