using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private bool worldControlDepthEnabled;
    private (GuiDialog Dialog, GuiElementTextButton Button, VrControlDepth Depth)? worldControl;
    private MeshCache worldControlMesh;

    private void RenderWorldControls(GuiDialog dialog, Action render)
    {
        if (!worldControlDepthEnabled || worldControl != null || suppressWorldHover || menuRay is not { } ray ||
            workspace.GeometryFor(dialog) == null)
        {
            render();
            return;
        }

        var held = input.HeldWorldButton(dialog);
        var selected = held ?? (!input.WorldPointerPressed && ReferenceEquals(dialog, ray.Dialog) && ray.PanelUv is { } uv
            ? VrControlCapture.HoverAt(dialog, MenuGuiPointer.RasterPoint(uv, workspace.Extent)) : null);
        if (selected == null)
        {
            render();
            return;
        }

        bool split = false;
        try
        {
            VrControlCapture.Render(render, button => !split && ReferenceEquals(button, selected) &&
                (split = graphics.TryBeginControlCapture(workspace.Extent)), graphics.BeginControlForeground);
        }
        finally
        {
            if (split) graphics.RestoreControlCapture(workspace.Extent);
        }
        if (split) worldControl = (dialog, selected, held != null ? VrControlDepth.Pressed : VrControlDepth.Hover);
    }

    private void ResolveWorldControlCapture()
    {
        if (worldControl is not { } split) return;
        // A layout/owner can change during the stock draw. Also keep a single
        // flat image for coverage probes and noncoincident cylinders that depth
        // test against other panels (their foreground must still cover the button).
        if (!suppressWorldHover && menuRay is { } ray && workspace.GeometryFor(split.Dialog) != null &&
            workspace.ViewGeometry is { } basis && (workspace.Modal != null || workspace.SharesCylinder(basis)) &&
            !coverageRequests.ContainsKey(split.Dialog) &&
            split.Button is { Visible: true, Enabled: true } &&
            (split.Depth == VrControlDepth.Pressed
                ? ReferenceEquals(input.HeldWorldButton(split.Dialog), split.Button)
                : ReferenceEquals(ray.Dialog, split.Dialog) && ray.PanelUv is { } uv &&
                  ReferenceEquals(VrControlCapture.HoverAt(split.Dialog,
                      MenuGuiPointer.RasterPoint(uv, workspace.Extent)), split.Button))) return;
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
        dialogSurfaces.Add(panel with { Mesh = GetMesh(ref worldControlMesh, geometry, split.Depth), Texture = control });
        dialogSurfaces.Add(panel with { Texture = foreground });
    }
}
