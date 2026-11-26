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
    private (GuiDialog Dialog, Vector2 Point, float Trigger)? workspaceHarnessSlotSample;
    private (Vector3 Direction, float[] Triggers)? workspaceHarnessRaySamples;

    internal bool IsWorldDialog(GuiDialog dialog) => capturedDialogs.ContainsKey(dialog);
    internal int WorkspaceCaptureCountForHarness => capturedDialogs.Count;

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
        if (workspaceHarnessSlotSample is { } slot)
        {
            workspaceHarnessSlotSample = null;
            Sample(manager, workspace.GeometryFor(slot.Dialog)!.Value, slot.Point, slot.Trigger, 0);
            return true;
        }
        if (workspaceHarnessRaySamples is { } aim)
        {
            workspaceHarnessRaySamples = null;
            var rotation = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, aim.Direction, Vector3.UnitY));
            foreach (float value in aim.Triggers)
                menuRay = UpdateSample(manager, panel, (Vector3.Zero, rotation), value, 0);
            return true;
        }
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

    internal void QueueWorkspaceRaySamplesForHarness(Vector3 direction, params float[] triggers)
    {
        if (!DialogWorkspaceHarness.Enabled || workspaceHarnessRaySamples.HasValue)
            throw new InvalidOperationException("The Dialog Workspace is not ready for simulated ray samples.");
        workspaceHarnessRaySamples = (direction, triggers);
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

    internal void QueueWorkspaceSlotSampleForHarness(GuiDialog dialog, ControllerSlotTarget slot, float trigger)
    {
        if (!DialogWorkspaceHarness.Enabled || workspaceHarnessSlotSample != null)
            throw new InvalidOperationException("The Dialog Workspace is not ready for a simulated slot sample.");
        workspaceHarnessSlotSample = (dialog, new(slot.Center.X, slot.Center.Y), trigger);
    }

    internal void TryBlockedWorkspaceSlotForHarness(ClientMain world, VrMenuPanelGeometry previousPanel,
        ControllerSlotTarget slot, GuiDialog modal)
    {
        var current = workspace.Geometry!.Value;
        var manager = world.clientSystems.OfType<GuiManager>().Single();
        var oldSlotPose = PixelAim(previousPanel, new(slot.Center.X, slot.Center.Y));
        var ray = UpdateSample(manager, current, oldSlotPose, 0, 0);
        if (ray.Dialog != null && !ReferenceEquals(ray.Dialog, modal))
            throw new InvalidOperationException("A simulated ray reached a panel behind Pause.");
        if (ray.Hit == null)
        {
            // Do not activate a Pause button if it occupies the old chest slot's screen position.
            UpdateSample(manager, current, oldSlotPose, 1, 0);
            UpdateSample(manager, current, oldSlotPose, 0, 0);
        }
    }

    internal void SampleWorkspaceRayForHarness(ClientMain world, Vector3 direction, params float[] triggers)
    {
        var panel = workspace.Geometry!.Value;
        var rotation = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, direction, Vector3.UnitY));
        var manager = world.clientSystems.OfType<GuiManager>().Single();
        foreach (float trigger in triggers)
            if (UpdateSample(manager, panel, (Vector3.Zero, rotation), trigger, 0).Hit != null)
                throw new InvalidOperationException("Expected a simulated ray outside the Settings panel.");
    }

    private GameInputBridge.MenuRay Sample(ClientMain world, VrMenuPanelGeometry panel, Vector2 pixel, float trigger, float scroll) =>
        Sample(world.clientSystems.OfType<GuiManager>().Single(), panel, pixel, trigger, scroll);

    private GameInputBridge.MenuRay Sample(GuiManager manager, VrMenuPanelGeometry panel, Vector2 pixel, float trigger, float scroll) =>
        UpdateSample(manager, panel, PixelAim(panel, pixel), trigger, scroll);

    private static (Vector3 Position, Quaternion Orientation) PixelAim(VrMenuPanelGeometry panel, Vector2 pixel)
    {
        Vector3 surface = Vector3.Transform(
            panel.SurfacePoint(pixel.X / panel.Extent.Width, pixel.Y / panel.Extent.Height), panel.PanelTransform);
        return (panel.Anchor.Position + Vector3.Transform(surface + Vector3.UnitZ, panel.Anchor.Heading), panel.Anchor.Heading);
    }

    private GameInputBridge.MenuRay UpdateSample(GuiManager manager, VrMenuPanelGeometry panel,
        (Vector3 Position, Quaternion Orientation) pose, float trigger, float scroll)
    {
        var target = new GameInputBridge.MenuTarget(workspace, null, World: new(manager, workspace));
        input.ObserveMenuXrFocus(true);
        return input.UpdateMenuPointer(target, pose, workspace.ViewGeometry ?? panel, trigger, false, scroll, 1f / 90)
            ?? throw new InvalidOperationException("Simulated Dialog Workspace ray was not accepted.");
    }
}
