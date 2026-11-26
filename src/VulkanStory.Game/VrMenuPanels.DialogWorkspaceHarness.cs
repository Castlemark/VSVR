using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private Vector2? workspaceHarnessClick;
    private Vector3? workspaceHarnessAim;
    private int workspaceHarnessClickStep;
    private (GuiDialog Dialog, GuiElement Control, float Trigger)? workspaceHarnessControlSample;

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

    internal void QueueWorkspaceAimClickForHarness(Vector3 direction)
    {
        if (!DialogWorkspaceHarness.Enabled || workspace.Geometry == null || workspaceHarnessClick.HasValue)
            throw new InvalidOperationException("The Dialog Workspace is not ready for a simulated click.");
        workspaceHarnessClick = Vector2.Zero;
        workspaceHarnessAim = direction;
        workspaceHarnessClickStep = 0;
    }

    private bool TrySampleWorkspaceClickForHarness(GuiManager manager, VrMenuPanelGeometry panel)
    {
        if (workspaceHarnessControlSample is { } held)
        {
            workspaceHarnessControlSample = null;
            Sample(manager, workspace.GeometryFor(held.Dialog)!.Value, ControlCenter(held.Control), held.Trigger, 0);
            return true;
        }
        if (workspaceHarnessClick is not { } point) return false;
        int step = workspaceHarnessClickStep++;
        float trigger = step == 1 ? 1 : 0;
        if (workspaceHarnessAim is { } direction)
        {
            var rotation = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, direction, Vector3.UnitY));
            UpdateSample(manager, panel, (Vector3.Zero, rotation), trigger, 0);
        }
        else Sample(manager, panel, point, trigger, 0);
        if (step == 2)
        {
            workspaceHarnessClick = null;
            workspaceHarnessAim = null;
        }
        return true;
    }

    internal void QueueWorkspaceControlSampleForHarness(GuiDialog dialog, GuiElement control, float trigger)
    {
        if (!DialogWorkspaceHarness.Enabled || workspaceHarnessControlSample != null)
            throw new InvalidOperationException("The Dialog Workspace is not ready for a simulated control sample.");
        workspaceHarnessControlSample = (dialog, control, trigger);
    }

    internal void SampleWorkspaceControlForHarness(ClientMain world, GuiDialog dialog, GuiElement control, params float[] triggers)
    {
        if (!DialogWorkspaceHarness.Enabled || workspace.GeometryFor(dialog) is not { } panel)
            throw new InvalidOperationException("The Dialog Workspace is not ready for simulated input.");
        foreach (float trigger in triggers) Sample(world, panel, ControlCenter(control), trigger, 0);
    }

    private static Vector2 ControlCenter(GuiElement control)
    {
        var bounds = control.Bounds;
        return new((float)(bounds.absX + bounds.InnerWidth / 2), (float)(bounds.absY + bounds.InnerHeight / 2));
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

    internal void ClickWorkspaceSlotForHarness(ClientMain world, GuiDialog dialog, ControllerSlotTarget slot)
    {
        if (!DialogWorkspaceHarness.Enabled || workspace.GeometryFor(dialog) is not { } panel)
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
        return UpdateSample(manager, panel, pose, trigger, scroll);
    }

    private GameInputBridge.MenuRay UpdateSample(GuiManager manager, VrMenuPanelGeometry panel,
        (Vector3 Position, Quaternion Orientation) pose, float trigger, float scroll)
    {
        var target = new GameInputBridge.MenuTarget(workspace, null, World: new(manager, workspace));
        input.ObserveMenuXrFocus(true);
        return input.UpdateMenuPointer(target, pose, panel, trigger, false, scroll, 1f / 90)
            ?? throw new InvalidOperationException("Simulated Dialog Workspace ray was not accepted.");
    }
}
