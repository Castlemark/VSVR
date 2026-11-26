using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private bool worldControlDepthEnabled;
    private WorldControlCapture? worldControl;
    private MeshCache worldControlMesh;

    private abstract record WorldControlCapture(GuiDialog Dialog, uint PointerRevision);
    private sealed record WorldButtonCapture(GuiDialog Dialog, uint PointerRevision,
        GuiElementTextButton Button, VrControlDepth Depth) : WorldControlCapture(Dialog, PointerRevision);

    private void RenderWorldControls(GuiDialog dialog, Action render)
    {
        if (worldControlDepthEnabled && workspace.Modal == null &&
            workspace.GeometryFor(dialog) is { } geometry &&
            dialog.Composers.Values.Any(VrControlCapture.HasShelf))
        {
            RenderShelfLayers(dialog, geometry, render);
            return;
        }

        if (worldControl != null || suppressWorldHover || menuRay is not { } ray ||
            workspace.GeometryFor(dialog) == null)
        {
            render();
            return;
        }

        if (TryRenderPauseSlider(dialog, render)) return;
        if (!worldControlDepthEnabled)
        {
            render();
            return;
        }

        var (selected, depth) = SelectWorldButton(dialog, ray);
        if (selected == null)
        {
            render();
            return;
        }

        bool split = false;
        uint revision = worldPointerRevision;
        try
        {
            VrControlCapture.Render(render, button => !split && ReferenceEquals(button, selected) &&
                (split = graphics.TryBeginControlCapture(workspace.Extent, world: true)), graphics.BeginControlForeground);
        }
        finally
        {
            if (split) graphics.RestoreControlCapture(workspace.Extent);
        }
        if (split)
            worldControl = new WorldButtonCapture(dialog, revision, selected, depth);
    }

    private (GuiElementTextButton? Button, VrControlDepth Depth) SelectWorldButton(GuiDialog dialog, GameInputBridge.MenuRay ray)
    {
        var held = input.HeldWorldButton(dialog);
        return (held ?? (!input.WorldPointerPressed && ReferenceEquals(dialog, ray.Dialog) && ray.PanelUv is { } uv
            ? VrControlCapture.HoverAt(dialog, MenuGuiPointer.RasterPoint(uv, workspace.Extent)) : null),
            held != null ? VrControlDepth.Pressed : VrControlDepth.Hover);
    }

    private void ResolveWorldControlCapture()
    {
        if (worldControl is not { } split) return;
        // A layout/owner can change during the stock draw. Also keep a single
        // flat image for coverage probes and noncoincident cylinders that depth
        // test against other panels (their foreground must still cover the button).
        if (split.PointerRevision == worldPointerRevision && !suppressWorldHover && menuRay is { } ray &&
            workspace.GeometryFor(split.Dialog) != null &&
            workspace.ViewGeometry is { } basis && (workspace.Modal != null || workspace.SharesCylinder(basis)) &&
            !coverageRequests.ContainsKey(split.Dialog) && (split switch
            {
                WorldButtonCapture button => button.Button is { Visible: true, Enabled: true } &&
                    (button.Depth == VrControlDepth.Pressed
                        ? ReferenceEquals(input.HeldWorldButton(button.Dialog), button.Button)
                        : ReferenceEquals(ray.Dialog, button.Dialog) && ray.PanelUv is { } uv &&
                          ReferenceEquals(VrControlCapture.HoverAt(button.Dialog,
                              MenuGuiPointer.RasterPoint(uv, workspace.Extent)), button.Button)),
                SliderCapture slider => ReferenceEquals(slider.Dialog, workspace.Modal) &&
                    ReferenceEquals(slider.Composer, slider.Dialog.SingleComposer) &&
                    ReferenceEquals(SelectedPauseSlider(slider.Dialog, slider.Composer, ray), slider.Slider),
                _ => false
            })) return;
        if (capturedDialogs.TryGetValue(split.Dialog, out int index))
            graphics.FlattenWorldControlCapture(index, workspace.Extent);
        worldControl = null;
    }

    private void AddWorldControlSurfaces(GuiDialog dialog, VrMenuPanelGeometry geometry)
    {
        if (worldControl is not { } split || !ReferenceEquals(split.Dialog, dialog)) return;
        var panel = dialogSurfaces[^1];
        var (control, foreground) = graphics.ControlImages;
        dialogTextures.Add(control);
        dialogTextures.Add(foreground);
        var (depth, model) = split switch
        {
            WorldButtonCapture button => (button.Depth, panel.Model),
            SliderCapture slider => (VrControlDepth.Hover, geometry.SliderTransform(slider.Pivot, slider.Tilt) * panel.Model),
            _ => throw new InvalidOperationException("Unknown world control capture.")
        };
        dialogSurfaces.Add(panel with { Mesh = GetMesh(ref worldControlMesh, geometry, depth), Texture = control, Model = model });
        dialogSurfaces.Add(panel with { Texture = foreground });
    }
}
