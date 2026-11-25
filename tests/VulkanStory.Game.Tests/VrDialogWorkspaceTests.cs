using System.Numerics;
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
