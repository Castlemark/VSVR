using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    internal bool IsWorldDialog(GuiDialog dialog) => workspace.Contains(dialog);

    internal void ScrollDialogWorkspaceForHarness(ClientMain world, GuiElement control)
    {
        if (!DialogWorkspaceHarness.Enabled || workspace.Geometry is not { } panel)
            throw new InvalidOperationException("The Dialog Workspace is not ready for simulated input.");
        var manager = world.clientSystems.OfType<GuiManager>().Single();
        var bounds = control.Bounds;
        var uv = new Vector2((float)(bounds.absX + bounds.InnerWidth / 2) / panel.Extent.Width,
            (float)(bounds.absY + bounds.InnerHeight / 2) / panel.Extent.Height);
        Vector3 point = Vector3.Transform(panel.SurfacePoint(uv.X, uv.Y), panel.PanelTransform);
        Vector3 origin = point + new Vector3(0, 0, 1);
        var pose = (panel.Anchor.Position + Vector3.Transform(origin, panel.Anchor.Heading), panel.Anchor.Heading);
        var target = new GameInputBridge.MenuTarget(workspace, null, World: new(manager, workspace));
        input.ObserveMenuXrFocus(true);
        input.UpdateMenuPointer(target, pose, panel, 0, false, 0, 1f / 90);
        var ray = input.UpdateMenuPointer(target, pose, panel, 0, false, 1, 1f / 90);
        if (ray is not { Hit: not null, PanelUv: { } hit })
            throw new InvalidOperationException("Simulated ray missed the stock Map.");
        var (x, y) = MenuGuiPointer.RasterPoint(hit, panel.Extent);
        if (!control.IsPositionInside(x, y) || !bounds.ParentBounds.PointInside(x, y))
            throw new InvalidOperationException($"Simulated ray at ({x}, {y}) fell outside the stock map element or its parent.");
    }
}
