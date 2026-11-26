using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private static readonly Type PauseDialog = AccessTools.TypeByName("Vintagestory.Client.NoObf.GuiDialogEscapeMenu");
    private readonly VrSliderMotion sliderMotion = new();
    private float sliderFrameDelta;
    private SliderCapture? sliderCapture => worldControl as SliderCapture;

    private sealed record SliderCapture(GuiDialog Dialog, uint PointerRevision, GuiComposer Composer,
        GuiElementSlider Slider, Vector2 Pivot, float Tilt) : WorldControlCapture(Dialog, PointerRevision);
    internal static bool IsPauseDialog(GuiDialog? dialog) => dialog != null && dialog.GetType() == PauseDialog;

    private bool TryRenderPauseSlider(GuiDialog dialog, Action render)
    {
        if (!IsPauseDialog(dialog) || !ReferenceEquals(workspace.Modal, dialog))
            return false;
        if (!VrSliderArtwork.Record ||
            workspace.GeometryFor(dialog) is not { } panel || menuRay is not { } ray ||
            VrPauseSliderHarness.Enabled && pauseSliderStage == 0 ||
            dialog.SingleComposer is not { Enabled: true, Composed: true } section ||
            SelectedPauseSlider(dialog, section, ray) is not { } slider)
        {
            sliderMotion.Sample(null, null, 0);
            return false;
        }

        var gesture = input.HeldWorldSlider;
        float tilt = sliderMotion.Sample(ReferenceEquals(gesture?.Slider, slider) ? gesture : null,
            input.WorldDragX, VrPauseSliderHarness.Enabled ? .05f : sliderFrameDelta);
        var bounds = slider.Bounds;
        Vector2 pivot = new((float)(bounds.renderX + bounds.InnerWidth / 2) / panel.Extent.Width,
            (float)(bounds.renderY + bounds.InnerHeight / 2) / panel.Extent.Height);
        uint revision = worldPointerRevision;
        bool started = false;
        try
        {
            VrSliderArtwork.Render(render, section, slider, () =>
            {
                if (!graphics.TryBeginControlCapture(panel.Extent, world: true)) return false;
                return started = true;
            }, graphics.BeginControlForeground);
        }
        finally
        {
            if (started) graphics.RestoreControlCapture(panel.Extent);
        }
        if (started) worldControl = new SliderCapture(dialog, revision, section, slider, pivot, tilt);
        return true;
    }

    private GuiElementSlider? SelectedPauseSlider(GuiDialog dialog, GuiComposer section, GameInputBridge.MenuRay ray)
    {
        var gesture = input.HeldWorldSlider;
        var slider = ReferenceEquals(gesture?.Dialog, dialog) ? gesture!.Slider :
            !input.WorldPointerPressed && ReferenceEquals(ray.Dialog, dialog) && ray.PanelUv is { } uv
                ? VrControlCapture.TopAt(section, MenuGuiPointer.RasterPoint(uv, workspace.Extent)) as GuiElementSlider
                : null;
        return slider is { Enabled: true, InsideClipBounds: null } && VrSliderArtwork.CanSeparate(section, slider)
            ? slider : null;
    }
}
