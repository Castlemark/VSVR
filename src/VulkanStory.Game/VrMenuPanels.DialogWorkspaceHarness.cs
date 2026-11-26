using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private Vector2? workspaceHarnessClick;
    private int workspaceHarnessClickStep;

    internal bool IsWorldDialog(GuiDialog dialog) => workspace.Contains(dialog);

    internal void QueueWorkspaceClickForHarness(GuiElement control)
    {
        if (!DialogWorkspaceHarness.Enabled || workspace.Geometry == null || workspaceHarnessClick.HasValue)
            throw new InvalidOperationException("The Dialog Workspace is not ready for a simulated click.");
        var bounds = control.Bounds;
        workspaceHarnessClick = new((float)(bounds.absX + bounds.InnerWidth / 2),
            (float)(bounds.absY + bounds.InnerHeight / 2));
        workspaceHarnessClickStep = 0;
    }

    private bool TrySampleWorkspaceClickForHarness(GuiManager manager, VrMenuPanelGeometry panel)
    {
        if (workspaceHarnessClick is not { } point) return false;
        int step = workspaceHarnessClickStep++;
        if (step == 2) workspaceHarnessClick = null;
        Sample(manager, panel, point, step == 1 ? 1 : 0, 0);
        return true;
    }

    internal void ScrollDialogWorkspaceForHarness(ClientMain world, GuiElement control)
    {
        if (!DialogWorkspaceHarness.Enabled || workspace.Geometry is not { } panel)
            throw new InvalidOperationException("The Dialog Workspace is not ready for simulated input.");
        var bounds = control.Bounds;
        var point = new Vector2((float)(bounds.absX + bounds.InnerWidth / 2),
            (float)(bounds.absY + bounds.InnerHeight / 2));
        Sample(world, panel, point, 0, 0);
        var ray = Sample(world, panel, point, 0, 1);
        if (ray is not { Hit: not null, PanelUv: { } hit })
            throw new InvalidOperationException("Simulated ray missed the stock Map.");
        var (x, y) = MenuGuiPointer.RasterPoint(hit, panel.Extent);
        if (!control.IsPositionInside(x, y) || !bounds.ParentBounds.PointInside(x, y))
            throw new InvalidOperationException($"Simulated ray at ({x}, {y}) fell outside the stock map element or its parent.");
    }

    internal void ClickWorkspaceSlotForHarness(ClientMain world, ControllerSlotTarget slot)
    {
        if (!DialogWorkspaceHarness.Enabled || workspace.Geometry is not { } panel)
            throw new InvalidOperationException("The Dialog Workspace is not ready for simulated input.");
        Vector2 point = new(slot.Center.X, slot.Center.Y);
        Sample(world, panel, point, 0, 0);
        Sample(world, panel, point, 1, 0);
        Sample(world, panel, point, 0, 0);
    }

    private GameInputBridge.MenuRay Sample(ClientMain world, VrMenuPanelGeometry panel, Vector2 pixel, float trigger, float scroll) =>
        Sample(world.clientSystems.OfType<GuiManager>().Single(), panel, pixel, trigger, scroll);

    private GameInputBridge.MenuRay Sample(GuiManager manager, VrMenuPanelGeometry panel, Vector2 pixel, float trigger, float scroll)
    {
        Vector3 surface = Vector3.Transform(
            panel.SurfacePoint(pixel.X / panel.Extent.Width, pixel.Y / panel.Extent.Height), panel.PanelTransform);
        var pose = (panel.Anchor.Position + Vector3.Transform(surface + Vector3.UnitZ, panel.Anchor.Heading), panel.Anchor.Heading);
        var target = new GameInputBridge.MenuTarget(workspace, null, World: new(manager, workspace));
        input.ObserveMenuXrFocus(true);
        return input.UpdateMenuPointer(target, pose, panel, trigger, false, scroll, 1f / 90)
            ?? throw new InvalidOperationException("Simulated Dialog Workspace ray was not accepted.");
    }
}
