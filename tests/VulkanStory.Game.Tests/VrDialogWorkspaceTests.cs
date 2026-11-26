using System.Numerics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrDialogWorkspaceTests
{
    [Fact]
    public void StockDispatchCapturesUnregisteredInteractiveDialogsButLeavesHudAlone()
    {
        var workspace = new VrDialogWorkspace();
        var stock = new FixtureDialog(EnumDialogType.Dialog);
        var hud = new FixtureDialog(EnumDialogType.HUD);
        var closed = new FixtureDialog(EnumDialogType.Dialog, open: false);
        List<GuiDialog> captured = [];

        foreach (var dialog in new[] { stock, hud, closed })
            workspace.Dispatch(dialog, 0.125f, (item, dt) =>
            {
                captured.Add(item);
                item.OnRenderGUI(dt);
            });

        Assert.Equal([stock], captured);
        Assert.Equal(0.125f, stock.Rendered);
        Assert.Equal(0.125f, hud.Rendered);
        Assert.Equal(0.125f, closed.Rendered);
    }

    [Fact]
    public void SingleDialogCentersItsSectionsWithoutChangingStockPointerCoordinates()
    {
        var workspace = new VrDialogWorkspace();
        var dialog = new FixtureDialog(EnumDialogType.Dialog);
        AddSection("left", 100, 100, 200, 300);
        AddSection("right", 400, 200, 200, 200);
        var heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        OpenXrEyeView left = new() { Position = new(0, 1.5f, -.03f),
            Orientation = Quaternion.CreateFromYawPitchRoll(MathF.PI / 2, .5f, .25f) };
        OpenXrEyeView right = left with { Position = new(0, 1.5f, .03f) };
        workspace.Capture(dialog, left, right, Quaternion.Identity);
        var panel = workspace.Geometry!.Value;
        var (width, height) = panel.Extent;
        var center = panel.Hit(Vector3.Zero, -Vector3.UnitZ)!.Value;

        Assert.Equal(350, center.Uv.X * width, 3);
        Assert.Equal(250, center.Uv.Y * height, 3);
        Assert.Equal(new Vector3(0, 1.5f, 0), panel.Anchor.Position);
        Assert.True(Quaternion.Dot(heading, panel.Anchor.Heading) > .99999f);
        Assert.Equal(-1, center.Position.Z, 5);
        Assert.Equal(0, center.Position.Y, 5);

        var first = panel.SurfacePoint(200.5f / width, 200.5f / height) + panel.Offset;
        var second = panel.SurfacePoint(500.5f / width, 300.5f / height) + panel.Offset;
        Assert.Equal(300 * 2.4f / width, second.X - first.X, 5);
        Assert.Equal(-100 * 2.4f / width, second.Y - first.Y, 5);
        Assert.Equal((200, 200), MenuGuiPoint(panel.Hit(Vector3.Zero, first)!.Value.Uv));
        Assert.Equal((500, 300), MenuGuiPoint(panel.Hit(Vector3.Zero, second)!.Value.Uv));

        workspace.Capture(dialog, left with { Orientation = Quaternion.Identity }, right, Quaternion.Identity);
        Assert.Equal(panel, workspace.Geometry);
        var secondDialog = new FixtureDialog(EnumDialogType.Dialog);
        workspace.Capture(secondDialog, left, right, Quaternion.Identity);
        Assert.Equal(panel.Anchor, workspace.Geometry!.Value.Anchor);
        Assert.Equal(0, workspace.Geometry.Value.Offset.X);
        Assert.Equal(0, workspace.Geometry.Value.Offset.Y);
        workspace.Close(secondDialog);
        workspace.Capture(dialog, left, right, Quaternion.Identity);
        Assert.Equal(panel, workspace.Geometry);

        (int X, int Y) MenuGuiPoint(Vector2 uv) =>
            Input.MenuGuiPointer.RasterPoint(uv, panel.Extent);

        void AddSection(string name, double x, double y, double w, double h)
        {
            var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
            composer.Composed = composer.Enabled = true;
            AccessTools.Field(typeof(GuiComposer), "bounds").SetValue(composer, new ElementBounds
            {
                ParentBounds = ElementBounds.Empty, absFixedX = x, absFixedY = y, absInnerWidth = w, absInnerHeight = h
            });
            dialog.Composers[name] = composer;
        }
    }

    [Fact]
    public void WorkspaceStaysOneMeterFromItsOpeningPoseUntilTheLastDialogCloses()
    {
        var workspace = new VrDialogWorkspace();
        var first = new FixtureDialog(EnumDialogType.Dialog);
        var second = new FixtureDialog(EnumDialogType.Dialog);
        OpenXrEyeView initial = new() { Position = new(0, 1, 0), Orientation = Quaternion.Identity };
        OpenXrEyeView turned = new() { Position = new(2, 1, 0),
            Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2) };
        workspace.Capture(first, initial, initial, Quaternion.Identity);
        var opening = workspace.Geometry!.Value;
        Assert.Equal(-1, (opening.SurfacePoint(.5f, .5f) + opening.Offset).Z);
        workspace.Capture(second, turned, turned, Quaternion.Identity);
        workspace.Close(first);
        Assert.Equal(opening, workspace.Geometry);
        workspace.Close(second);
        Assert.Null(workspace.Geometry);
        workspace.Capture(first, turned, turned, Quaternion.Identity);
        Assert.Equal(turned.Position, workspace.Geometry!.Value.Anchor.Position);
        Assert.Equal(turned.Orientation, workspace.Geometry.Value.Anchor.Heading);
    }

    internal sealed class FixtureDialog(EnumDialogType type, bool open = true) : GuiDialog(null!)
    {
        public override EnumDialogType DialogType => type;
        public override string ToggleKeyCombinationCode => null!;
        public override bool IsOpened() => open;
        public override bool ShouldReceiveMouseEvents() => open;
        internal float Rendered;
        public override void OnRenderGUI(float deltaTime)
        {
            base.OnRenderGUI(deltaTime);
            Rendered += deltaTime;
        }
    }
}
