using System.Numerics;
using HarmonyLib;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrSliderMotionTests
{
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
    public void TiltMovesOppositeEndsInDepthWithoutMovingTheHit(bool cylindrical)
    {
        var shape = cylindrical ? VrMenuPanelShape.Cylinder : VrMenuPanelShape.Flat;
        var panel = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900), Shape: shape);
        var pivot = new Vector2(.53f, .4f);
        var center = panel.ControlPoint(pivot.X, pivot.Y, VrControlDepth.Hover);
        var left = panel.ControlPoint(.48f, pivot.Y, VrControlDepth.Hover);
        var right = panel.ControlPoint(.58f, pivot.Y, VrControlDepth.Hover);
        var transform = panel.SliderTransform(pivot, .12f);
        Assert.True(Vector3.Distance(center, Vector3.Transform(center, transform)) < .00001f);
        Assert.True(Vector3.Transform(left, transform).Z < left.Z);
        Assert.True(Vector3.Transform(right, transform).Z > right.Z);
        var target = panel.SurfacePoint(pivot.X, pivot.Y);
        var hit = Assert.IsType<(Vector3 Position, Vector2 Uv)>(panel.Hit(Vector3.Zero, Vector3.Normalize(target)));
        Assert.True(Vector2.Distance(hit.Uv, pivot) < .00001f);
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
