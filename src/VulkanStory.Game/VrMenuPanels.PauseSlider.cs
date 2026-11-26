using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private static readonly Type PauseDialog = AccessTools.TypeByName("Vintagestory.Client.NoObf.GuiDialogEscapeMenu");
    private readonly VrSliderMotion sliderMotion = new();
    private float sliderFrameDelta;
    private SliderCapture? sliderCapture;

    private sealed record SliderCapture(GuiDialog Owner, Vector2 Pivot, float Tilt, uint PointerRevision);
    internal static bool IsPauseDialog(GuiDialog? dialog) => dialog != null && dialog.GetType() == PauseDialog;

    private void RenderPauseSlider(GuiDialog dialog, Action render)
    {
        if (!IsPauseDialog(dialog) || !ReferenceEquals(workspace.Modal, dialog))
        {
            render();
            return;
        }
        if (!VrSliderArtwork.Record ||
            workspace.GeometryFor(dialog) is not { } panel || suppressWorldHover ||
            VrPauseSliderHarness.Enabled && pauseSliderStage == 0 ||
            dialog.SingleComposer is not { Enabled: true, Composed: true } section)
        {
            sliderMotion.Sample(null, null, 0);
            render();
            return;
        }

        var gesture = input.HeldWorldSlider;
        var ray = menuRay;
        var slider = ReferenceEquals(gesture?.Dialog, dialog) ? gesture!.Slider :
            ray is { PanelUv: { } uv } && ReferenceEquals(ray.Value.Dialog, dialog)
                ? VrControlCapture.TopAt(section, Input.MenuGuiPointer.RasterPoint(uv, panel.Extent)) as GuiElementSlider
                : null;
        if (ray == null || slider is not { Enabled: true, InsideClipBounds: null } ||
            !VrSliderArtwork.CanSeparate(section, slider))
        {
            sliderMotion.Sample(null, null, 0);
            render();
            return;
        }

        float tilt = sliderMotion.Sample(ReferenceEquals(gesture?.Slider, slider) ? gesture : null,
            input.WorldDragX, VrPauseSliderHarness.Enabled ? .05f : sliderFrameDelta);
        var bounds = slider.Bounds;
        Vector2 pivot = new((float)(bounds.renderX + bounds.InnerWidth / 2) / panel.Extent.Width,
            (float)(bounds.renderY + bounds.InnerHeight / 2) / panel.Extent.Height);
        bool started = false;
        try
        {
            VrSliderArtwork.Render(render, section, slider, () =>
            {
                if (!graphics.TryBeginControlCapture(panel.Extent, world: true)) return false;
                sliderCapture = new(dialog, pivot, tilt, worldPointerRevision);
                return started = true;
            }, graphics.BeginControlForeground);
        }
        finally
        {
            if (started) graphics.RestoreControlCapture(panel.Extent);
        }
    }

    private void AddPauseSliderSurfaces(GuiDialog dialog, VrMenuPanelGeometry panel, VrMenuPanelGeometry basis,
        VulkanDevice.MenuSurface flat)
    {
        if (sliderCapture is not { } motion || !ReferenceEquals(dialog, motion.Owner)) return;
        var (slider, foreground) = graphics.ControlImages;
        bool stillCurrent = motion.PointerRevision == worldPointerRevision && menuRay != null;
        var transform = stillCurrent
            ? panel.SliderTransform(motion.Pivot, motion.Tilt) * panel.PanelTransform * basis.TransformFrom(panel)
            : flat.Model;
        dialogSurfaces.Add(flat with
        {
            Mesh = stillCurrent ? GetMesh(ref controlMesh, panel, VrControlDepth.Hover) : flat.Mesh,
            Texture = slider, Model = transform
        });
        dialogSurfaces.Add(flat with { Texture = foreground });
        dialogTextures.Add(slider);
        dialogTextures.Add(foreground);
    }
}
