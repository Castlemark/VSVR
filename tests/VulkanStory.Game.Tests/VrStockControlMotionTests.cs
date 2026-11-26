using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrStockControlMotionTests
{
    [Fact]
    public void SwitchMovesInOppositeDirectionsForItsTwoResultingStates()
    {
        var motion = new VrStockControlMotion();
        var control = new object();

        Assert.True(motion.Switch(control, true, true, .05f) > 0);
        Assert.True(motion.Switch(control, true, false, .05f) < 0);
        Assert.Equal(0, motion.Switch(new object(), false, true, .05f));
    }

    [Fact]
    public void ScrollbarRespondsToVerticalMovementAndStopsOnRelease()
    {
        var motion = new VrStockControlMotion();
        var drag = new object();
        Assert.Equal(0, motion.Scrollbar(drag, 20, .016f));
        Assert.True(motion.Scrollbar(drag, 30, .016f) > 0);
        Assert.True(motion.Scrollbar(drag, 24, .016f) < 0);
        Assert.Equal(0, motion.Scrollbar(drag, 24, .25f));
        Assert.Equal(0, motion.Scrollbar(null, 10, .016f));
        Assert.Equal(0, motion.Scrollbar(new object(), 90, .016f));
    }
}
