using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private Vector2? workspaceHarnessClick;
    private Vector3? workspaceHarnessAim;
    private int workspaceHarnessClickStep;
    private (GuiDialog Dialog, GuiElement Control, float[] Triggers, VrMenuPanelGeometry? PassiveFace)? workspaceHarnessControlSample;
    internal VrMenuPanelGeometry? PassiveChatFaceForHarness { get; private set; }
    internal VrMenuPanelGeometry? MinimapFaceForHarness { get; private set; }
    private (GuiDialog Dialog, Vector2 Point, float Trigger)? workspaceHarnessSlotSample;
    private (Vector3 Direction, float[] Triggers)? workspaceHarnessRaySamples;
    private (VrMenuPanelGeometry Panel, Vector2 Point)? workspaceHarnessHiddenSlot;

    internal bool IsWorldDialog(GuiDialog dialog) => capturedDialogs.ContainsKey(dialog);
    internal int WorkspaceCaptureCountForHarness => capturedDialogs.Count;

    internal TextureCaptureData CaptureCenteredModalReferenceForHarness(int eye, GuiDialog dialog, float cx, float cy)
    {
        var extent = workspace.Extent;
        var geometry = new VrMenuPanelLayout(VrMenuPanelShape.Cylinder, 2.4f, 1, VrMenuPanelAnchor.OnOpen, Radius: 1)
            .Place((Vector3.Zero, Quaternion.Identity), extent);
        var center = geometry.SurfacePoint(cx / extent.Width, cy / extent.Height);
        float yaw = (cx / extent.Width - .5f) * 2.4f;
        var surface = new VulkanDevice.MenuSurface(GetMesh(ref worldMesh, geometry), CapturedDialogTexture(dialog),
            Matrix4x4.CreateTranslation(0, -center.Y, 0) * Matrix4x4.CreateRotationY(yaw),
            Premultiplied: true);
        Device.SelectOpenXrCompositionScratch(eye);
        try
        {
            Device.DrawMenuProjection(eye, [surface], Vector4.Zero, geometry.Anchor);
            return Device.ReadTextureForParity(Device.DefaultColorTextureId)
                ?? throw new InvalidOperationException("Missing centered reference eye.");
        }
        finally { Device.SelectOpenXrCompositionScratch(null); }
    }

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
        if (workspaceHarnessHiddenSlot is { } hidden)
        {
            workspaceHarnessHiddenSlot = null;
            var pose = PixelAim(hidden.Panel, hidden.Point);
            foreach (float sample in new[] { 0f, 1f, 0f })
                if (UpdateSample(manager, panel, pose, sample, 0).Dialog != null)
                    throw new InvalidOperationException("The hidden chest sample did not miss the active panel.");
            return true;
        }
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
            var geometry = workspace.GeometryFor(held.Dialog)!.Value;
            var pixel = ControlCenter(held.Control);
            var pose = held.PassiveFace is { } passive ? OverlapAim(geometry, pixel, passive) : PixelAim(geometry, pixel);
            foreach (float value in held.Triggers)
                menuRay = UpdateSample(manager, geometry, pose, value, 0);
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

    internal void QueueWorkspaceControlSampleForHarness(GuiDialog dialog, GuiElement control, params float[] triggers)
    {
        if (!DialogWorkspaceHarness.Enabled || workspaceHarnessControlSample != null)
            throw new InvalidOperationException("The Dialog Workspace is not ready for a simulated control sample.");
        workspaceHarnessControlSample = (dialog, control, triggers, null);
    }

    internal void QueuePassiveOverlapSampleForHarness(GuiDialog dialog, GuiElement control, VrMenuPanelGeometry? passive)
    {
        if (!DialogWorkspaceHarness.Enabled || workspaceHarnessControlSample != null || passive == null)
            throw new InvalidOperationException("The passive overlap fixture has no visible panel or is already queued.");
        workspaceHarnessControlSample = (dialog, control, [0, 1, 0], passive);
    }

    private (Vector3 Position, Quaternion Orientation) OverlapAim(VrMenuPanelGeometry panel, Vector2 pixel,
        VrMenuPanelGeometry passive)
    {
        var local = panel.ControlPoint(pixel.X / panel.Extent.Width, pixel.Y / panel.Extent.Height, VrControlDepth.Flat);
        var target = panel.Anchor.Position + Vector3.Transform(local + panel.Offset, panel.Anchor.Heading);
        var head = Xr.MenuEye(0);
        // Search a bounded area in front of the left hand, not points next to the button.
        foreach (float side in new[] { -.20f, -.10f, -.30f })
        foreach (float drop in new[] { -.25f, -.15f, -.35f })
        foreach (float forward in new[] { -.25f, -.15f, -.35f })
        {
            var origin = head.Position + Vector3.Transform(new Vector3(side, drop, forward), head.Orientation);
            var direction = Vector3.Normalize(target - origin);
            var localOrigin = passive.ToLocal(origin);
            var controlOrigin = panel.ToLocal(origin);
            if (passive.Hit(localOrigin, Vector3.Transform(direction, Quaternion.Inverse(passive.Anchor.Heading))) is not { } hit ||
                panel.Hit(controlOrigin, Vector3.Transform(direction, Quaternion.Inverse(panel.Anchor.Heading))) is not { } button ||
                Vector3.DistanceSquared(localOrigin, hit.Position) >= Vector3.DistanceSquared(controlOrigin, button.Position))
                continue;
            return (origin, Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, direction, Vector3.UnitY)));
        }
        throw new InvalidOperationException("No simulated left-controller ray hit the passive HUD before the foreground button.");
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

    internal static Vector2 ControlCenter(GuiElement control)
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
        => ClickWorkspacePointForHarness(world, dialog, new(slot.Center.X, slot.Center.Y));

    internal void ClickWorkspacePointForHarness(ClientMain world, GuiDialog dialog, Vector2 point)
    {
        if (!DialogWorkspaceHarness.Enabled || workspace.GeometryFor(dialog) is not { } panel)
            throw new InvalidOperationException("The Dialog Workspace is not ready for simulated input.");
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

    internal void QueueBlockedWorkspaceSlotForHarness(VrMenuPanelGeometry previousPanel, ControllerSlotTarget slot)
    {
        if (!DialogWorkspaceHarness.Enabled || workspaceHarnessHiddenSlot != null)
            throw new InvalidOperationException("The Dialog Workspace is not ready for a hidden chest sample.");
        workspaceHarnessHiddenSlot = (previousPanel, new(slot.Center.X, slot.Center.Y));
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

    private static Vector3 RaisedPointForHarness(RaisedControl raised, Vector2 pixel)
    {
        var panel = raised.Geometry;
        var point = raised.Face.Support.ControlPoint(pixel.X / panel.Extent.Width, pixel.Y / panel.Extent.Height,
            raised.Pose.Depth, raised.Shelf);
        return Vector3.Transform(point, raised.Face.Model(panel.PanelTransform));
    }

    private static (Vector3 Position, Quaternion Orientation) PixelAim(VrMenuPanelGeometry panel, Vector2 pixel)
    {
        Vector3 surface = Vector3.Transform(
            panel.SurfacePoint(pixel.X / panel.Extent.Width, pixel.Y / panel.Extent.Height), panel.PanelTransform);
        var inward = panel.InwardNormal(surface);
        var direction = Vector3.Transform(-inward, panel.Anchor.Heading);
        return (panel.Anchor.Position + Vector3.Transform(surface + inward * .5f, panel.Anchor.Heading),
            Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, direction, Vector3.UnitY)));
    }

    private GameInputBridge.MenuRay UpdateSample(GuiManager manager, VrMenuPanelGeometry panel,
        (Vector3 Position, Quaternion Orientation) pose, float trigger, float scroll)
    {
        var target = new GameInputBridge.MenuTarget(workspace, null, World: new(manager, workspace));
        input.ObserveMenuXrFocus(true);
        return UpdateMenuPointer(target, pose, workspace.ViewGeometry ?? panel, trigger, false, scroll, 1f / 90)
            ?? throw new InvalidOperationException("Simulated Dialog Workspace ray was not accepted.");
    }
}
