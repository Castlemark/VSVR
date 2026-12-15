using Silk.NET.Vulkan;
using Vintagestory.API.Client;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class StereoWorkspaceTests
{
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

        // Four 16 MiB histories, 8 MiB primary motion, 12 MiB quad motion and 8 MiB sharpen.
        Assert.Equal(92 * MiB, workspace.Reserve(oit: true) - spatial);
    }

    [Fact]
    public void UnequalEyesDropTemporalClaimsAndCreditsTogetherOnFallback()
    {
        var left = new GameGraphicsAdapter.FrameWorkspace();
        var right = new GameGraphicsAdapter.FrameWorkspace();
        left.Plan(1024, 1024, false, 2, true, Image);
        left.Plan(1024, 1024, false, 1, true, Image);
        right.Plan(512, 1024, false, 1, true, Image);
        // Spatial images consume 26.25 MiB per megapixel, without OIT.
        Assert.Equal(86 * MiB + MiB / 4, left.Reserve(false));
        Assert.Equal(43 * MiB + MiB / 8, right.Reserve(false));

        var targets = new FrameBufferRef[28];
        targets[(int)EnumFrameBuffer.Primary] = new() { ColorTextureIds = [1, 0, 2] };
        targets[GameGraphicsAdapter.QuadMotionIndex] = new() { ColorTextureIds = [3], DepthTextureId = 4 };
        right.CreditTargets(targets, [], -1, id => id is 1 or 4 ? 2 * MiB : 4 * MiB);
        Assert.Equal(31 * MiB + MiB / 8, right.Reserve(false));
        right.Plan(512, 1024, false, 1, false, Image);
        right.CreditTargets(targets, [], -1, id => id is 1 or 4 ? 2 * MiB : 4 * MiB);
        Assert.Equal(11 * MiB + MiB / 8, right.Reserve(false));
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
