using System.Numerics;
using HarmonyLib;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrSliderMotionTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void PullPastAnEndHoldsMoreTiltThanMotionAndEasesBack(int direction)
    {
        var drag = new VrSliderMotion();
        var gesture = new object();
        drag.SamplePull(gesture, 100, 160, 0, .016f);
        float moving = drag.SamplePull(gesture, 100 + direction * 12, 160, 0, .016f);
        float firstPull = drag.SamplePull(gesture, 100 + direction * 60, 160, direction * .22f, .016f);
        float held = firstPull;
        for (int i = 0; i < 20; i++)
            held = drag.SamplePull(gesture, 100 + direction * 60, 160, direction * .22f, .016f);
        Assert.True(direction * moving < 0);
        Assert.True(direction * held < direction * firstPull);
        Assert.True(Math.Abs(held) > Math.Abs(moving));
        float released = drag.SamplePull(null, null, 160, 0, .016f);
        Assert.InRange(-direction * released, .01f, -direction * held);
        for (int i = 0; i < 32; i++) released = drag.SamplePull(null, null, 160, 0, .016f);
        Assert.Equal(0, released);
    }

    [Fact]
    public void DragStartsLevelThenReversesAndSettlesWithoutRelease()
    {
        var drag = new VrSliderMotion();
        var slider = new object();
        Assert.Equal(0, drag.Sample(slider, 100, .02f));
        float right = drag.Sample(slider, 120, .02f);
        Assert.True(right > 0);
        Assert.True(drag.Sample(slider, 110, .02f) < 0);
        Assert.Equal(0, drag.Sample(slider, 110, .25f));
        Assert.True(drag.Sample(slider, 115, .02f) > 0);
    }

    [Fact]
    public void ReleaseOrReplacementDoesNotTransferTilt()
    {
        var drag = new VrSliderMotion();
        var slider = new object();
        var replacement = new object();
        drag.Sample(slider, 20, .02f);
        Assert.True(drag.Sample(slider, 200, .02f) > 0);
        Assert.Equal(0, drag.Sample(replacement, 200, .02f));
        Assert.True(drag.Sample(replacement, 20, .02f) < 0);
        Assert.Equal(0, drag.Sample(null, null, .02f));
        Assert.Equal(0, drag.Sample(slider, 200, .02f));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RightwardPullTipsRightEndAwayFromTheViewer(bool cylindrical)
    {
        var shape = cylindrical ? VrMenuPanelShape.Cylinder : VrMenuPanelShape.Flat;
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900), Shape: shape);
        var pivot = new Vector2(.53f, .4f);
        var center = panel.ControlPoint(pivot.X, pivot.Y, VrControlDepth.Hover);
        var left = panel.ControlPoint(.48f, pivot.Y, VrControlDepth.Hover);
        var right = panel.ControlPoint(.58f, pivot.Y, VrControlDepth.Hover);
        var drag = new VrSliderMotion();
        var gesture = new object();
        drag.SamplePull(gesture, 100, 160, 0, .016f);
        float yaw = drag.SamplePull(gesture, 112, 160, 0, .016f);
        var pose = new VrMenuPanels.ControlPose(VrControlDepth.Hover, pivot);
        var transform = (pose with { Yaw = yaw }).Transform(panel);
        var level = pose.Transform(panel);
        Assert.True(Vector3.Distance(center, Vector3.Transform(center, transform)) < .00001f);
        Assert.True(Vector3.Transform(left, transform).Z > Vector3.Transform(left, level).Z);
        Assert.True(Vector3.Transform(right, transform).Z < Vector3.Transform(right, level).Z);
    }

    [Fact]
    public void PinnedStockAssemblySupportsSharedArtworkAndGestureHooks()
    {
        var harmony = new Harmony("vulkanstory.tests.pause-slider");
        try
        {
            VrControlCapture.Validate();
            VrControlArtwork.Validate();
            VrControlCapture.Install(harmony);
            VrControlArtwork.Install(harmony);
            VrDropdownCapture.Install(harmony);
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }
}
