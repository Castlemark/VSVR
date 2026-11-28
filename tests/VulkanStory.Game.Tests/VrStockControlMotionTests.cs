using Xunit;
using System.Numerics;

namespace VulkanStory.Game.Tests;

public sealed class VrStockControlMotionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HoverStartsFlushAndAddsItsTravelOnTheAuthoredSupport(bool flat)
    {
        var geometry = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900),
            Shape: flat ? VrMenuPanelShape.Flat : VrMenuPanelShape.Cylinder, SurfaceOffset: -.015f);
        var pivot = new Vector2(.76f, .52f);
        var support = geometry.ControlPoint(pivot.X, pivot.Y, VrControlDepth.Flat);
        var normal = geometry.InwardNormal(support + geometry.Offset);
        var hovered = new VrMenuPanels.ControlPose(VrControlDepth.Hover, pivot, LiftScale: .5f);
        var hoverMeshCenter = geometry.ControlPoint(pivot.X, pivot.Y, VrControlDepth.Hover);
        var hoverCenter = Vector3.Transform(hoverMeshCenter, hovered.Transform(geometry));

        Assert.Equal(.026f, Vector3.Dot(hoverCenter - support, normal), 5);
    }

    [Theory]
    [InlineData(.76f, .16f)]
    [InlineData(.24f, -.16f)]
    public void ScrollingLiftsTheLeadingEdgeWithoutSlidingAcrossCurvedPanel(float u, float pitch)
    {
        var geometry = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900));
        Vector2 pivot = new(u, .5f);
        var center = geometry.ControlPoint(pivot.X, pivot.Y, VrControlDepth.Hover);
        var normal = geometry.InwardNormal(center + geometry.Offset);
        var right = Vector3.Cross(Vector3.UnitY, normal);
        var leadingEdge = center - Vector3.UnitY * MathF.CopySign(.1f, pitch);
        var pose = new VrMenuPanels.ControlPose(VrControlDepth.Hover, pivot, Pitch: pitch);
        Vector3 movement = Vector3.Transform(leadingEdge, pose.Transform(geometry)) - leadingEdge;
        Assert.InRange(MathF.Abs(Vector3.Dot(movement, right)), 0, .00001f);
        Assert.True(Vector3.Dot(movement, normal) > 0);
    }

    [Fact]
    public void HoverSpringsPastItsTargetAndSettlesAtDoubledLiftAndOneAndAHalfScale()
    {
        var control = new object();
        var lift = new VrControlLift();
        Assert.Equal(0, lift.Sample(control, VrControlDepth.Hover, 0));
        float overshoot = lift.Sample(control, VrControlDepth.Hover, .04f);
        for (int i = 0; i < 3; i++) lift.Sample(control, VrControlDepth.Hover, .1f);
        float settled = lift.Sample(control, VrControlDepth.Hover, 0);
        Assert.True(overshoot > settled);

        var geometry = new VrMenuPanelGeometry((Vector3.Zero, Quaternion.Identity), (1600, 900));
        var pivot = new Vector2(.76f, .5f);
        var center = geometry.ControlPoint(pivot.X, pivot.Y, VrControlDepth.Hover);
        var transform = new VrMenuPanels.ControlPose(VrControlDepth.Hover, pivot, Lift: settled).Transform(geometry);
        var raised = Vector3.Transform(center, transform);
        var edge = Vector3.Transform(center + Vector3.UnitY * .1f, transform);
        Assert.Equal(.052f, Vector3.Distance(raised, geometry.SurfacePoint(pivot.X, pivot.Y)), 5);
        Assert.Equal(.15f, Vector3.Distance(edge, raised), 5);
    }

    [Fact]
    public void PressRetargetsFromTheCurrentLiftWithoutJumping()
    {
        var control = new object();
        var lift = new VrControlLift();
        float hovered = lift.Sample(control, VrControlDepth.Hover, .04f);
        Assert.Equal(hovered, lift.Sample(control, VrControlDepth.Pressed, 0));
        float pressing = lift.Sample(control, VrControlDepth.Pressed, .02f);
        float pressed = lift.Sample(control, VrControlDepth.Pressed, .1f);
        Assert.True(hovered > pressing && pressing > pressed);
        Assert.Equal(pressed, lift.Sample(control, VrControlDepth.Hover, 0));
        Assert.Equal(0, lift.Sample(new object(), VrControlDepth.Hover, 0));
    }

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
