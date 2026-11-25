using System.Numerics;
using Silk.NET.OpenXR;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrMenuTrackingTests
{
    [Theory]
    [InlineData(StructureType.EventDataInteractionRenderModelsChangedExt)]
    [InlineData(StructureType.EventDataInteractionProfileChanged)]
    public void ModelsWorkWithoutPointerAndRefreshOnlyWhenRequested(StructureType modelChange)
    {
        int syncs = 0, refreshes = 0, poses = 0;
        var tracking = new OpenXrRuntime.MenuTracking(() => ++syncs > 0,
            () => throw new InvalidOperationException("Model sampling must not read pointer input."),
            () => refreshes++, hand =>
            {
                poses++;
                return hand == 1
                    ? new XrRuntime.XrMenuControllerModel([1], new(Vector3.One, Quaternion.Identity), [], [], [], null)
                    : null;
            });

        var first = tracking.Controllers();
        Assert.Null(first.Left);
        Assert.NotNull(first.Right);
        tracking.Controllers();
        Assert.Equal((1, 1, 2), (syncs, refreshes, poses));

        tracking.ClearFrame();
        tracking.ObserveEvent(modelChange);
        Assert.Equal((1, 1, 2), (syncs, refreshes, poses));
        tracking.Controllers();
        Assert.Equal((2, 2, 4), (syncs, refreshes, poses));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PointerAndModelsShareSyncInEitherOrderAndDoNotReuseStaleSamples(bool modelsFirst)
    {
        int syncs = 0, aims = 0, poses = 0;
        bool syncAvailable = true;
        var tracking = new OpenXrRuntime.MenuTracking(() =>
        {
            syncs++;
            return syncAvailable;
        }, () =>
        {
            aims++;
            return new(new(Vector3.One, Quaternion.Identity), .7f);
        }, () => { }, _ =>
        {
            poses++;
            return new([1], new(Vector3.One, Quaternion.Identity), [], [], [], null);
        });

        if (modelsFirst) Assert.NotNull(tracking.Controllers().Left);
        Assert.Equal(.7f, tracking.Pointer().Trigger);
        if (!modelsFirst)
        {
            Assert.Equal(0, poses);
            Assert.NotNull(tracking.Controllers().Left);
        }
        Assert.Equal((1, 1, 2), (syncs, aims, poses));

        tracking.ClearFrame();
        syncAvailable = false;
        Assert.Null(tracking.Controllers().Left);
        Assert.Null(tracking.Pointer().Aim);
        Assert.Equal((2, 1, 2), (syncs, aims, poses));
    }
}
