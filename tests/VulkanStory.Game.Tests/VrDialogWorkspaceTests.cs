using System.Numerics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using VulkanStory.Render.Vulkan.Vr;
using Xunit;

namespace VulkanStory.Game.Tests;

public sealed class VrDialogWorkspaceTests
{
    [Theory]
    [InlineData(typeof(GuiElementTextButton))]
    [InlineData(typeof(GuiElementSlider))]
    [InlineData(typeof(GuiElementScrollbar))]
    public void HeldStockControlBelongsOnlyToTheDialogAndComposerThatReceivedItsPress(Type type)
    {
        var dialog = new FixtureDialog(EnumDialogType.Dialog);
        var other = new FixtureDialog(EnumDialogType.Dialog);
        var element = (GuiElement)RuntimeHelpers.GetUninitializedObject(type);
        var page = Composer(element);
        dialog.Composers["page"] = other.Composers["page"] = page;
        var gesture = new Input.MenuGuiPointer.WorldGesture(default, EnumMouseButton.Left, dialog);
        gesture.ReceivedDown(other);
        gesture.ObserveControlPress(element);
        Assert.Null(Held());
        gesture.ReceivedDown(dialog);
        gesture.ObserveControlPress(element);

        Assert.Same(element, Held());
        Assert.Null(gesture.HeldControl(other));
        // Even reusing the element on a new composer must not transfer the press.
        dialog.Composers["page"] = Composer(element);
        Assert.Null(Held());
        dialog.Composers["page"] = page;
        Assert.Null(Held());

        GuiElement? Held() => gesture.HeldControl(dialog);

        static GuiComposer Composer(GuiElement element)
        {
            var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
            composer.Composed = composer.Enabled = true;
            AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder")
                .SetValue(composer, new List<GuiElement> { element });
            return composer;
        }
    }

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
        var basis = workspace.ViewGeometry!.Value;
        var center = workspace.HitPanel(dialog, Vector3.Zero, -Vector3.UnitZ)!.Value;

        Assert.Equal(350, center.Uv.X * width, 3);
        Assert.Equal(250, center.Uv.Y * height, 3);
        Assert.Equal(new Vector3(0, 1.5f, 0), panel.Anchor.Position);
        Assert.True(Quaternion.Dot(heading, basis.Anchor.Heading) > .99999f);
        Assert.Equal(-1, center.Position.Z, 5);
        Assert.Equal(0, center.Position.Y, 5);

        var first = panel.SurfacePoint(200.5f / width, 200.5f / height) + panel.Offset;
        var second = panel.SurfacePoint(500.5f / width, 300.5f / height) + panel.Offset;
        Assert.Equal(1, new Vector2(first.X, first.Z).Length(), 5);
        Assert.Equal(1, new Vector2(second.X, second.Z).Length(), 5);
        Assert.Equal(300 * 2.4f / width,
            MathF.Atan2(second.X, -second.Z) - MathF.Atan2(first.X, -first.Z), 5);
        Assert.Equal(-100 * 2.4f / width, second.Y - first.Y, 5);
        Assert.Equal((200, 200), MenuGuiPoint(panel.Hit(Vector3.Zero, first)!.Value.Uv));
        Assert.Equal((500, 300), MenuGuiPoint(panel.Hit(Vector3.Zero, second)!.Value.Uv));

        workspace.Capture(dialog, left with { Orientation = Quaternion.Identity }, right, Quaternion.Identity);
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
    public void ReflowStartsAtTheVisiblePoseAndPlacesTheNewPanelImmediately()
    {
        var workspace = new VrDialogWorkspace();
        var a = PanelDialog();
        var b = PanelDialog();
        OpenXrEyeView eye = new() { Orientation = Quaternion.Identity };
        workspace.Capture(a, eye, eye, Quaternion.Identity);
        workspace.Capture(b, eye, eye, Quaternion.Identity);
        Assert.Equal(0, Center(a), 5);
        Assert.Equal(-.15f, Center(b), 5);
        workspace.Arrange(eye, eye, Quaternion.Identity, .075f);
        Assert.InRange(Center(a), .04f, .11f);
        float interrupted = Center(a);
        var third = PanelDialog();
        workspace.Capture(third, eye, eye, Quaternion.Identity);
        Assert.Equal(interrupted, Center(a), 5);
        Assert.Equal(0, Center(third), 5);
        workspace.Arrange(eye, eye, Quaternion.Identity, .15f);
        Assert.Equal(.30f, Center(a), 5);

        float Center(GuiDialog dialog)
        {
            var geometry = workspace.GeometryFor(dialog)!.Value;
            var point = Vector3.Transform(
                geometry.SurfacePoint(100f / geometry.Extent.Width, 100f / geometry.Extent.Height) + geometry.Offset,
                geometry.Anchor.Heading);
            Assert.Equal(1, new Vector2(point.X, point.Z).Length(), 5);
            return MathF.Atan2(point.X, -point.Z);
        }
    }

    private static FixtureDialog PanelDialog()
    {
        var dialog = new FixtureDialog(EnumDialogType.Dialog);
        var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
        composer.Composed = composer.Enabled = true;
        AccessTools.Field(typeof(GuiComposer), "bounds").SetValue(composer, new ElementBounds
        {
            ParentBounds = ElementBounds.Empty, absInnerWidth = new VrDialogWorkspace().Extent.Width / 2.4 * .25,
            absInnerHeight = 200
        });
        dialog.Composers["panel"] = composer;
        return dialog;
    }

    [Fact]
    public void OverlappingReflowHitsTheNearerPanelUnlessStockModalOwnsInput()
    {
        var workspace = new VrDialogWorkspace();
        var survivor = PanelDialog();
        var opened = PanelDialog();
        OpenXrEyeView eye = new() { Position = new(0, 0, .1f), Orientation = Quaternion.Identity };
        workspace.Capture(survivor, eye, eye, Quaternion.Identity);
        eye = eye with { Position = Vector3.Zero, Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -.12f) };
        workspace.Capture(opened, eye, eye, Quaternion.Identity);

        var basis = workspace.ViewGeometry!.Value;
        Vector3 direction = basis.ToLocal(new(-.1f, 0, -1)) - basis.ToLocal(Vector3.Zero);
        Assert.Same(survivor, workspace.Hit(Vector3.Zero, direction, null)?.Dialog);
        Assert.Same(opened, workspace.Hit(Vector3.Zero, direction, opened)?.Dialog);
        workspace.ProbeCoverage = (dialog, _, _) => ReferenceEquals(dialog, survivor) ? false : true;
        Assert.Same(opened, workspace.Hit(Vector3.Zero, direction, null)?.Dialog);
        workspace.ProbeCoverage = (dialog, _, _) => ReferenceEquals(dialog, survivor) ? null : true;
        Assert.Same(survivor, workspace.Hit(Vector3.Zero, direction, null)?.Dialog);
        workspace.ProbeCoverage = (_, _, _) => false;
        Assert.Null(workspace.Hit(Vector3.Zero, direction, null));
    }

    [Fact]
    public void ReferenceSpaceChangeUnderModalPreservesWorldPoseAndPausedSlide()
    {
        var workspace = new VrDialogWorkspace();
        var survivor = PanelDialog();
        var modal = new FixtureDialog(EnumDialogType.Dialog, modal: true);
        modal.Composers["page"] = PanelDialog().Composers["panel"];
        OpenXrEyeView eye = new() { Position = new(1, 2, 3), Orientation = Quaternion.Identity };
        workspace.Capture(survivor, eye, eye, Quaternion.Identity);
        workspace.Capture(PanelDialog(), eye, eye, Quaternion.Identity);
        workspace.Arrange(eye, eye, Quaternion.Identity, .05f);
        var before = workspace.GeometryFor(survivor)!.Value;
        workspace.SetModal(modal);
        workspace.Arrange(eye, eye, Quaternion.Identity);
        var rotation = Quaternion.CreateFromYawPitchRoll(.4f, .1f, 0);
        var translation = new Vector3(.3f, .2f, -.8f);
        var turned = eye with { Position = new(-6, 2, 1),
            Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1) };
        workspace.Arrange(turned, turned, rotation, .15f, translation);
        workspace.Close(modal);
        workspace.Arrange(turned, turned, rotation, translation: translation);
        var after = workspace.GeometryFor(survivor)!.Value;
        Assert.InRange(Vector3.Distance(WorldPoint(before), Vector3.Transform(WorldPoint(after), rotation) + translation), 0, .00001f);
        workspace.Arrange(turned, turned, rotation, .1f, translation);
        Assert.InRange(Vector3.Distance(WorldPoint(after), WorldPoint(workspace.GeometryFor(survivor)!.Value)), .09f, .11f);

        static Vector3 WorldPoint(VrMenuPanelGeometry panel) =>
            panel.Anchor.Position + Vector3.Transform(panel.SurfacePoint(.5f, .5f) + panel.Offset, panel.Anchor.Heading);
    }

    [Fact]
    public void WorkspaceReanchorsOnOpenButNotOnCloseOrHeadTurn()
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
        var moved = workspace.Geometry!.Value;
        Assert.Equal(turned.Position, moved.Anchor.Position);
        Assert.Equal(turned.Orientation, moved.Anchor.Heading);
        workspace.Close(first);
        workspace.Arrange(initial, initial, Quaternion.Identity);
        Assert.Equal(moved, workspace.Geometry);
        workspace.Close(second);
        Assert.Null(workspace.Geometry);
        workspace.Capture(first, turned, turned, Quaternion.Identity);
        Assert.Equal(turned.Position, workspace.Geometry!.Value.Anchor.Position);
        Assert.Equal(turned.Orientation, workspace.Geometry.Value.Anchor.Heading);
    }

    [Fact]
    public void BlockingModalAloneReceivesCaptureAndHitsThenRestoresTheRow()
    {
        var workspace = new VrDialogWorkspace();
        var inventory = new FixtureDialog(EnumDialogType.Dialog);
        var chest = new FixtureDialog(EnumDialogType.Dialog);
        var pause = new FixtureDialog(EnumDialogType.Dialog, modal: true);
        var secondModal = new FixtureDialog(EnumDialogType.Dialog, modal: true);
        foreach (var dialog in new[] { inventory, chest, pause, secondModal })
            Compose(dialog, 300, 240);
        OpenXrEyeView forward = new() { Orientation = Quaternion.Identity };
        OpenXrEyeView turned = forward with { Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .5f) };
        workspace.Open(inventory);
        workspace.Open(chest);
        workspace.Arrange(forward, forward, Quaternion.Identity);
        var inventoryPose = workspace.GeometryFor(inventory);
        var chestPose = workspace.GeometryFor(chest);

        workspace.SetModal(pause);
        workspace.Open(pause);
        workspace.Open(secondModal);
        workspace.Arrange(turned, turned, Quaternion.Identity);
        List<GuiDialog> captured = [];
        foreach (var dialog in new[] { inventory, chest, pause, secondModal })
            workspace.Dispatch(dialog, .125f, (item, _) => captured.Add(item));
        Assert.Equal([pause], captured);
        Assert.Equal(0, inventory.Rendered);
        Assert.Null(workspace.GeometryFor(chest));
        Assert.Same(pause, workspace.Hit(Vector3.Zero, -Vector3.UnitZ, pause)!.Value.Dialog);
        Assert.Null(workspace.Hit(Vector3.Zero, new Vector3(.2f, 0, -1), pause));
        var modalAnchor = workspace.ViewGeometry!.Value.Anchor;
        Assert.Equal(turned.Orientation, modalAnchor.Heading);

        Compose(pause, 480, 360);
        workspace.Arrange(forward, forward, Quaternion.Identity);
        Assert.Equal(modalAnchor, workspace.ViewGeometry!.Value.Anchor);
        Assert.Same(pause, workspace.Hit(Vector3.Zero, -Vector3.UnitZ, pause)!.Value.Dialog);

        workspace.Close(pause);
        workspace.Close(secondModal);
        workspace.SetModal(null);
        workspace.Arrange(turned, turned, Quaternion.Identity);
        Assert.Equal(inventoryPose, workspace.GeometryFor(inventory));
        Assert.Equal(chestPose, workspace.GeometryFor(chest));
        Assert.Same(chest, workspace.Hit(Vector3.Zero, new Vector3(-.2f, 0, -1), null)!.Value.Dialog);
        Assert.Same(inventory, workspace.Hit(Vector3.Zero, new Vector3(.2f, 0, -1), null)!.Value.Dialog);

        static void Compose(GuiDialog dialog, int width, int height)
        {
            var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
            composer.Composed = composer.Enabled = true;
            AccessTools.Field(typeof(GuiComposer), "bounds").SetValue(composer, new ElementBounds
            {
                ParentBounds = ElementBounds.Empty, absFixedX = 100, absFixedY = 100,
                absInnerWidth = width, absInnerHeight = height
            });
            dialog.Composers["page"] = composer;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovingBackgroundDialogInvalidatesAnExistingModalPointerSample(bool becomesIneligible)
    {
        var workspace = new VrDialogWorkspace();
        var background = new FixtureDialog(EnumDialogType.Dialog);
        var modal = new FixtureDialog(EnumDialogType.Dialog, modal: true);
        workspace.Open(background);
        workspace.SetModal(modal);
        uint sampled = workspace.LayoutRevision;

        if (becomesIneligible)
        {
            background.SuppressRenderEvents = true;
            Assert.True(workspace.RemoveIneligibleDialogs());
        }
        else Assert.True(workspace.Close(background));

        Assert.NotEqual(sampled, workspace.LayoutRevision);
        Assert.Same(modal, workspace.Modal);
    }

    internal sealed class FixtureDialog(EnumDialogType type, bool open = true, bool modal = false) : GuiDialog(null!)
    {
        public override EnumDialogType DialogType => type;
        public override string ToggleKeyCombinationCode => null!;
        public override bool IsOpened() => open;
        public override bool ShouldReceiveMouseEvents() => open;
        internal bool SuppressRenderEvents { get; set; }
        public override bool ShouldReceiveRenderEvents() => open && !SuppressRenderEvents;
        public override bool CaptureAllInputs() => modal;
        internal float Rendered;
        public override void OnRenderGUI(float deltaTime)
        {
            base.OnRenderGUI(deltaTime);
            Rendered += deltaTime;
        }
    }
}
