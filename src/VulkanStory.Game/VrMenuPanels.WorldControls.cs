using Vintagestory.API.Client;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private bool worldControlDepthEnabled;
    private WorldWidgetCapture? worldControl;
    private MeshCache worldControlMesh;

    private sealed record WorldWidgetCapture(GuiDialog Dialog, uint PointerRevision,
        GuiElement Widget, ControlPose Pose, bool Held);

    private void RenderWorldControls(GuiDialog dialog, Action render)
    {
        if (worldControlDepthEnabled && workspace.Modal == null &&
            workspace.GeometryFor(dialog) is { } shelfGeometry &&
            dialog.Composers.Values.Any(VrControlCapture.HasShelf))
        {
            RenderShelfLayers(dialog, shelfGeometry, render);
            return;
        }

        if (worldControl != null || suppressWorldHover || menuRay is not { } ray ||
            workspace.GeometryFor(dialog) is not { } geometry)
        {
            render();
            return;
        }

        if (!worldControlDepthEnabled)
        {
            render();
            return;
        }

        var (selected, held) = SelectWorldControl(dialog, ray);
        if (selected == null)
        {
            if (ReferenceEquals(dialog, ray.Dialog) && !input.WorldPointerPressed)
                StockControlPose(null, null, default, world: true, 0);
            render();
            return;
        }

        bool split = false;
        uint revision = worldPointerRevision;
        var pose = StockControlPose(selected, held ? input.WorldPressToken : null, geometry, world: true, worldControlFrameDelta);
        try
        {
            VrControlCapture.Render(render, selected, dialog.Composers.Values, _ => !split &&
                (split = graphics.TryBeginControlCapture(workspace.Extent, world: true)), graphics.BeginControlForeground);
        }
        finally
        {
            if (split) graphics.RestoreControlCapture(workspace.Extent);
        }
        if (split)
            worldControl = new WorldWidgetCapture(dialog, revision, selected, pose, held);
    }

    private (GuiElement? Widget, bool Held) SelectWorldControl(GuiDialog dialog, GameInputBridge.MenuRay ray)
    {
        var held = input.HeldWorldControl(dialog);
        var selected = held ?? (!input.WorldPointerPressed && ReferenceEquals(dialog, ray.Dialog) && ray.PanelUv is { } uv
            ? VrControlCapture.HoverAt(dialog, MenuGuiPointer.RasterPoint(uv, workspace.Extent)) : null);
        if (FlatPauseSliderHarnessReference(selected)) return default;
        return selected != null && VrControlCapture.Eligible(selected) ? (selected, held != null) : default;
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
            !coverageRequests.ContainsKey(split.Dialog) &&
            SelectWorldControl(split.Dialog, ray) == (split.Widget, split.Held)) return;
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
        dialogSurfaces.Add(panel with { Mesh = GetMesh(ref worldControlMesh, geometry, split.Pose.Depth),
            Texture = control, Model = split.Pose.Transform(geometry) * panel.Model });
        dialogSurfaces.Add(panel with { Texture = foreground });
    }
}
