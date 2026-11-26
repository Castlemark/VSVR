using System.Numerics;
using Vintagestory.API.Client;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private readonly VrStockControlMotion frontEndMotion = new(), worldMotion = new();
    private readonly VrSliderMotion frontEndSliderMotion = new(), worldSliderMotion = new();
    private ControlPose frontEndControlPose;
    private float worldControlFrameDelta;

    private void ResetStockControlMotion()
    {
        StockControlPose(null, null, default, world: false, 0);
        StockControlPose(null, null, default, world: true, 0);
    }

    private readonly record struct ControlPose(VrControlDepth Depth, Vector2 Pivot = default,
        float Yaw = 0, float Pitch = 0)
    {
        internal Matrix4x4 Transform(VrMenuPanelGeometry geometry, bool shelf = false)
        {
            if (Yaw == 0 && Pitch == 0) return Matrix4x4.Identity;
            var center = geometry.ControlPoint(Pivot.X, Pivot.Y, Depth, onShelf: shelf);
            return Matrix4x4.CreateTranslation(-center) *
                (Pitch != 0 ? Matrix4x4.CreateRotationX(Pitch) : Matrix4x4.CreateRotationY(-Yaw)) *
                Matrix4x4.CreateTranslation(center);
        }
    }

    private ControlPose StockControlPose(GuiElement? selected, object? gesture, VrMenuPanelGeometry geometry,
        bool world, float delta)
    {
        var motion = world ? worldMotion : frontEndMotion;
        var slider = world ? worldSliderMotion : frontEndSliderMotion;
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
        float sliderYaw = slider.Sample(selected is GuiElementSlider ? gesture : null, input.WorldDragX, delta);
        if (selected == null) return default;

        var depth = gesture != null ? selected switch
        {
            GuiElementTextButton or GuiElementToggleButton { Toggleable: false } => VrControlDepth.Pressed,
            GuiElementEditableTextBase { HasFocus: true } => VrControlDepth.Focused,
            _ => VrControlDepth.Hover
        } : VrControlDepth.Hover;
        var bounds = selected.Bounds;
        return new(depth, new((float)(bounds.renderX + bounds.InnerWidth / 2) / geometry.Extent.Width,
            (float)(bounds.renderY + bounds.InnerHeight / 2) / geometry.Extent.Height), yaw + sliderYaw, pitch);
    }
}
