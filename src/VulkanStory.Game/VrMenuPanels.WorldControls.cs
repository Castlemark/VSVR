using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private bool worldControlDepthEnabled;
    private WorldWidgetCapture? worldControl;
    private sealed record WorldWidgetCapture(GuiDialog Dialog, GuiElement Widget, ControlPose Pose, bool Held, int Texture);

    private bool CanCaptureWorldControl((int Width, int Height) extent) =>
        graphics.CanBeginControlCapture(extent, world: true);

    private void RenderWorldControls(GuiDialog dialog, Action render)
    {
        if (worldControlDepthEnabled && workspace.GeometryFor(dialog) is { } geometry)
        {
            using var fixture = EquipmentFixtureForHarness?.OverrideSlots(dialog);
            OptionsSettingsOwner.RenderHost(dialog);
            RenderShelfLayers(dialog, geometry, render);
            return;
        }
        render();
    }

    private (GuiElement? Widget, bool Held) SelectWorldControl(GuiDialog dialog, GameInputBridge.MenuRay ray)
    {
        var sections = dialog.Composers.Values;
        var held = input.HeldWorldControl(dialog);
        var selected = held ?? (!input.WorldPointerPressed && ReferenceEquals(dialog, ray.Dialog) && ray.PanelUv is { } uv
            ? ray.Widget ?? VrControlCapture.HoverAt(dialog, MenuGuiPointer.RasterPoint(uv, workspace.Extent)) : null);
        if (FlatPauseSliderHarnessReference(selected)) return default;
        return (SelectPanelControl(sections, selected, workspace.Extent), held != null);
    }

    private ControlPose WorldControlPose(GuiDialog dialog, GuiElement selected, bool held, VrMenuPanelGeometry geometry)
    {
        var pose = StockControlPose(selected, held ? input.WorldPressToken : null, geometry, world: true, worldControlFrameDelta);
        return pose with { PreserveForeground = VrControlCapture.HasAuthoredCover(dialog.Composers.Values, selected) };
    }

}
