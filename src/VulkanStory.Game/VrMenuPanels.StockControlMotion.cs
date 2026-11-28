using System.Numerics;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private readonly VrStockControlMotion frontEndMotion = new(), worldMotion = new();
    private readonly VrSliderMotion frontEndSliderMotion = new(), worldSliderMotion = new();
    private readonly VrControlLift frontEndLift = new(), worldLift = new();
    private ControlPose frontEndControlPose;
    private float worldControlFrameDelta;
    private bool ControlLiftEnabled => DepthSettings.VrControlLiftCm > 0;
    private float ControlArtworkCorrection => Math.Clamp(DepthSettings.VrRaisedArtworkOpacityPercent * .01f, 0, 1);

    private void ResetStockControlMotion()
    {
        StockControlPose(null, null, default, world: false, 0);
        StockControlPose(null, null, default, world: true, 0);
    }

    internal readonly record struct ControlPose(VrControlDepth Depth, Vector2 Pivot = default,
        float Yaw = 0, float Pitch = 0, float? Lift = null, Vector2 HalfSize = default, bool PreserveForeground = false,
        float LiftScale = 1, float HoverGrowth = .5f, bool PreserveArtworkOpacity = false)
    {
        private float ActualLift => Lift ?? VrControlLift.Weight(Depth);
        private float Elevation => ActualLift * LiftScale;
        private float Scale => 1 + HoverGrowth * (ActualLift / VrControlLift.Weight(VrControlDepth.Hover));

        internal Matrix4x4 Transform(VrMenuPanelGeometry geometry, bool shelf = false)
        {
            if (Depth == VrControlDepth.Flat) return Matrix4x4.Identity;
            geometry = geometry.ForControl(Pivot);
            var center = geometry.ControlPoint(Pivot.X, Pivot.Y, Depth, onShelf: shelf);
            var baseline = geometry.ControlPoint(Pivot.X, Pivot.Y, VrControlDepth.Flat, onShelf: shelf);
            var normal = geometry.InwardNormal(center + geometry.Offset);
            var right = Vector3.Cross(Vector3.UnitY, normal);
            var basis = Matrix4x4.CreateWorld(Vector3.Zero, -normal, Vector3.UnitY);
            var inverseBasis = Matrix4x4.Transpose(basis);
            var rotation = Pitch != 0 ? Matrix4x4.CreateFromAxisAngle(right, -Pitch) : Matrix4x4.CreateRotationY(-Yaw);
            return Matrix4x4.CreateTranslation(-center) * inverseBasis * Matrix4x4.CreateScale(Scale, Scale, 1) *
                basis * rotation * Matrix4x4.CreateTranslation(baseline + normal * Elevation);
        }

        internal VulkanDevice.MenuShadow? Shadow(VulkanDevice.MenuSurface parent, VrMenuPanelGeometry geometry) =>
            Elevation > 0 && HalfSize.X > 0 && HalfSize.Y > 0
                ? SurfaceShadow(parent, geometry, Pivot, HalfSize * Scale,
                    Math.Clamp(ActualLift / VrControlLift.Weight(VrControlDepth.Hover), 0, 1) * .32f)
                : null;
    }

    private ControlPose StockControlPose(GuiElement? selected, object? gesture, VrMenuPanelGeometry geometry,
        bool world, float delta)
    {
        var motion = world ? worldMotion : frontEndMotion;
        var slider = world ? worldSliderMotion : frontEndSliderMotion;
        var lift = world ? worldLift : frontEndLift;
        float liftScale = DepthSettings.VrControlLiftCm * (.01f / .052f);
        if (!ControlLiftEnabled || VrControlCapture.IsDisabled(selected)) selected = null;
        var toggleState = selected switch
        {
            GuiElementSwitch item => item.On,
            GuiElementSwitchOld item => item.On,
            GuiElementToggleButton { Toggleable: true } item => item.On,
            _ => (bool?)null
        };
        float yaw = motion.Switch(toggleState.HasValue ? selected : null, gesture != null, toggleState == true, delta);
        float pitch = motion.Scrollbar(selected is GuiElementScrollbar { mouseDownOnScrollbarHandle: true }
            ? gesture : null, input.MenuDragY, delta);
        float sliderYaw = selected is GuiElementSlider dragged
            ? slider.SamplePull(gesture, input.WorldDragX, (float)dragged.Bounds.InnerWidth, input.SliderOverpull, delta)
            : slider.SamplePull(null, null, 1, 0, delta);
        if (selected is not GuiElementSlider) sliderYaw = 0;
        if (selected == null)
        {
            lift.Reset();
            return default;
        }

        var depth = gesture != null ? selected switch
        {
            GuiElementTextButton or GuiElementToggleButton { Toggleable: false } => VrControlDepth.Pressed,
            GuiElementEditableTextBase { HasFocus: true } => VrControlDepth.Focused,
            _ => VrControlDepth.Hover
        } : VrControlDepth.Hover;
        float liftMeters = lift.Sample(selected, depth, VrControlDepthScenario.Enabled && !world ? .05f : delta);
        return ControlFootprint(selected, geometry, depth) with
        {
            Yaw = yaw + sliderYaw, Pitch = pitch, Lift = liftMeters, LiftScale = liftScale, HoverGrowth = liftScale > 0 ? .5f : 0
        };
    }

    private ControlPose ControlFootprint(GuiElement control, VrMenuPanelGeometry geometry, VrControlDepth depth)
    {
        var bounds = control.Bounds;
        return new(depth, new((float)(bounds.renderX + bounds.InnerWidth / 2) / geometry.Extent.Width,
            (float)(bounds.renderY + bounds.InnerHeight / 2) / geometry.Extent.Height),
            HalfSize: new((float)bounds.InnerWidth / (2 * geometry.Extent.Width), (float)bounds.InnerHeight / (2 * geometry.Extent.Height)),
            PreserveArtworkOpacity: PreservesStockOpacity(control));
    }

    internal static bool PreservesStockOpacity(GuiElement control) =>
        control is GuiElementSlider or GuiElementScrollbar or GuiElementDropDown or
            GuiElementSwitch or GuiElementSwitchOld or GuiElementToggleButton { Toggleable: true };
}
