using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;
using System.Numerics;
using Xunit;

namespace VulkanStory.Game.Tests;

// Retained cases from ControllerInputArbitrationTests at migration baseline
// 386e0d05386d0b228b439d09aeca851428f7bbf3, exercised through the new adapter.
/// <summary>Checks physical/touch/controller hold arbitration, focus cleanup, text routing, and cumulative wheel state.</summary>
/// <remarks>Uses an uninitialized platform with recording handlers; physical SDL devices are not exercised.</remarks>
public sealed class InputArbitrationTests
{
    /// <summary>Records delivered game key/mouse events and the last key/wheel payload.</summary>
    private sealed class Probe : KeyEventHandler, MouseEventHandler
    {
        internal readonly List<string> Events = new();
        internal KeyEvent? LastKey;
        internal MouseWheelEventArgs? Wheel;
        internal (int X, int Y)? Hover;
        internal readonly List<(bool Down, int X, int Y)> Buttons = new();
        public void OnKeyDown(KeyEvent e) { LastKey = e; Events.Add("key-down:" + e.KeyCode); }
        public void OnKeyUp(KeyEvent e) => Events.Add("key-up:" + e.KeyCode);
        public void OnKeyPress(KeyEvent e) => Events.Add("text:" + e.KeyChar);
        public void OnMouseDown(MouseEvent e) { Events.Add("mouse-down:" + e.Button); Buttons.Add((true, e.X, e.Y)); }
        public void OnMouseUp(MouseEvent e) { Events.Add("mouse-up:" + e.Button); Buttons.Add((false, e.X, e.Y)); }
        public void OnMouseMove(MouseEvent e) => Hover = (e.X, e.Y);
        public void OnMouseWheel(MouseWheelEventArgs e) => Wheel = e;
    }

    [Fact]
    public void WorkspaceCrossDialogReleaseVisitsChestAndCleansUpInventoryWhenChestHandlesIt()
    {
        using var gui = new WorkspaceInput();
        var source = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180), recordOutsideRelease: true);
        var destination = new GuiProbe(ElementBounds.Fixed(1000, 340, 280, 220));
        var chest = OpenStock(typeof(GuiDialogBlockEntityInventory));
        var inventory = OpenStock(typeof(GuiDialogInventory));
        gui.Add(chest, destination);
        gui.Add(inventory, source);

        gui.Sample(700, 400, 0, dialog: inventory);
        gui.Sample(700, 400, 1, dialog: inventory);
        gui.Sample(1100, 400, 1, dialog: chest);
        gui.Sample(1100, 400, 0, dialog: chest);

        Assert.Equal((1100, 400), destination.Hover);
        Assert.Equal([(false, 1100, 400)], destination.Buttons);
        Assert.Equal([(true, 700, 400), (false, -1, -1)], source.Buttons);

        // Stock slot selection/placement is press-driven; release itself does not place.
        gui.Sample(1100, 400, 1, dialog: chest);
        Assert.Equal([(false, 1100, 400), (true, 1100, 400)], destination.Buttons);
    }

    private static GuiDialog OpenStock(Type type)
    {
        var dialog = (GuiDialog)RuntimeHelpers.GetUninitializedObject(type);
        AccessTools.Field(typeof(GuiDialog), "Composers").SetValue(dialog, new GuiDialog.DlgComposers(dialog));
        AccessTools.Field(typeof(GuiDialog), "opened").SetValue(dialog, true);
        return dialog;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReservedTriggerPreemptsSecondaryCapture(bool triggerReleasedFirst)
    {
        var fixture = new Fixture();
        var probe = new GuiProbe();
        var target = GuiTarget(probe);
        var center = (Vector3.Zero, Quaternion.Identity);
        void Sample(float trigger, bool secondary) =>
            fixture.Input.UpdateMenuPointer(target, center, new(center, (1600, 900)), trigger, secondary);
        Sample(0, false);
        Sample(0, true);
        Sample(1, true);
        Sample(triggerReleasedFirst ? 0 : 1, triggerReleasedFirst);
        Sample(0, false);
        Assert.Equal([EnumMouseButton.Right, EnumMouseButton.Left], probe.PressButtons);
        Assert.Equal([EnumMouseButton.Right, EnumMouseButton.Left], probe.ReleaseButtons);
        Assert.Equal([(true, 800, 450), (false, -1, -1), (true, 800, 450), (false, 800, 450)], probe.Buttons);
    }

    [Theory]
    [InlineData(VrControls.Simple, "LeftMenu", "RightMenu")]
    [InlineData(VrControls.Touch, "LeftMenu", "LeftSqueeze", "RightSqueeze", "LeftStickClick", "RightStickClick")]
    public void FallbackControlsAreAssignableAndReportPresses(string profile, params string[] controls)
    {
        var input = new Fixture().Input;
        bool touch = profile == VrControls.Touch;
        void Sample(bool down)
        {
            var left = new XrRuntime.HandTracking(profile, default, default, null, null, null,
                Menu: down, Squeeze: touch ? (down ? .8f : 0f) : null, StickClick: touch ? down : null);
            var right = touch ? left with { Menu = null } : left;
            input.ResolveFrame(new(down ? 2 : 1, 1, 1, true, default, left, right, 1), false, null, null);
        }
        Sample(false);
        Sample(true);
        foreach (var name in controls)
        {
            var binding = new VrBinding(name);
            Assert.True(binding.Available(input.Frame.Device), name);
            Assert.True(input.Frame.Captured.HasFlag(binding.Source), name);
            new VrLayouts().Assign(new(profile, profile, VrControls.Supported(profile)), VrCommands.Jump, binding, false);
        }
    }

    [Fact]
    public void WorkspaceBumperSendsStockRightButtonPressAndRelease()
    {
        using var gui = new WorkspaceInput(trackFocus: true);
        var top = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180));
        var below = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180));
        var chest = OpenStock(typeof(GuiDialogBlockEntityInventory));
        var inventory = OpenStock(typeof(GuiDialogInventory));
        gui.Add(chest, top);
        gui.Add(inventory, below);
        inventory.Focus();

        gui.Sample(700, 400, 0, bumper: false, dialog: chest);
        gui.Sample(700, 400, 0, bumper: true, dialog: chest);
        gui.Sample(700, 400, 0, bumper: true, dialog: chest);
        gui.Sample(700, 400, 0, bumper: false, dialog: chest);

        Assert.Equal([EnumMouseButton.Right], top.PressButtons);
        Assert.Equal([EnumMouseButton.Right], top.ReleaseButtons);
        Assert.Equal([(true, 700, 400), (false, 700, 400)], top.Buttons);
        Assert.Empty(below.PressButtons);
        Assert.True(chest.Focused);
        Assert.False(inventory.Focused);
    }

    [Fact]
    public void WorkspaceScrollOnlyReachesTheHoveredPanelAtOverlappingStockCoordinates()
    {
        using var gui = new WorkspaceInput();
        var top = new GuiProbe(ElementBounds.Fixed(610, 300, 160, 180));
        var below = new GuiProbe(ElementBounds.Fixed(610, 300, 500, 180));
        var chest = OpenStock(typeof(GuiDialogBlockEntityInventory));
        var inventory = OpenStock(typeof(GuiDialogInventory));
        gui.Add(chest, top, ElementBounds.Fixed(610, 300, 300, 180));
        gui.Add(inventory, below);

        gui.Sample(700, 400, 0, scroll: 0, dialog: chest);
        gui.Sample(700, 400, 0, scroll: 1, dialog: chest);
        gui.Sample(850, 400, 0, scroll: 0, dialog: inventory);
        gui.Sample(850, 400, 0, scroll: -1, dialog: inventory);
        gui.Sample(1150, 400, 0, scroll: 0, dialog: chest);
        gui.Sample(1150, 400, 0, scroll: 1, dialog: chest);

        Assert.Equal([1], top.Wheel);
        Assert.Equal([-1], below.Wheel);
        Assert.Null(gui.GameplayWheel);
    }

    [Fact]
    public void TraditionalCursorTakeoverRequiresNeutralBeforeStickCanScrollAgain()
    {
        using var gui = new WorkspaceInput();
        var control = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180));
        gui.Add(OpenStock(typeof(GuiDialogInventory)), control);
        gui.Sample(700, 400, 0, scroll: 0);
        gui.Sample(700, 400, 0, scroll: 1);
        Assert.Equal([1], control.Wheel);

        gui.WarpCursor();
        gui.Sample(780, 400, 0, scroll: 1);
        for (int i = 0; i < 30; i++) gui.Sample(780, 400, 0, scroll: 1);
        Assert.Equal([1], control.Wheel);

        gui.Sample(780, 400, 0, scroll: 0);
        gui.Sample(780, 400, 0, scroll: 1);
        Assert.Equal([1, 1], control.Wheel);
    }

    [Fact]
    public void WorkspaceThumbstickZoomsStockMapWithoutScrollingTheDialogBehindIt()
    {
        using var gui = new WorkspaceInput();
        var mapDialog = OpenStock(typeof(Vintagestory.GameContent.GuiDialogWorldMap));
        AccessTools.Field(mapDialog.GetType(), "dialogType").SetValue(mapDialog, EnumDialogType.Dialog);
        var map = (Vintagestory.GameContent.GuiElementMap)RuntimeHelpers.GetUninitializedObject(
            typeof(Vintagestory.GameContent.GuiElementMap));
        map.Bounds = ElementBounds.Fixed(0, 0, 240, 180);
        var mapSection = ElementBounds.Fixed(610, 300, 240, 180);
        map.ZoomLevel = 1;
        map.CurrentBlockViewBounds = new(0, 0, 0, 240, 0, 180);
        map.chunkViewBoundsBefore = new();
        map.viewChanged = (_, _) => { };
        map.viewChangedSync = (_, _, _, _) => { };
        foreach (string name in new[] { "nowVisible", "nowHidden" })
        {
            var field = AccessTools.Field(map.GetType(), name);
            field.SetValue(map, Activator.CreateInstance(field.FieldType));
        }
        var behind = new GuiProbe(ElementBounds.Fixed(610, 300, 500, 180));
        gui.Add(mapDialog, map, mapSection, useSingleComposer: false);
        map.Bounds.ParentBounds = mapSection;
        gui.Add(new VrDialogWorkspaceTests.FixtureDialog(EnumDialogType.Dialog), behind);

        gui.Sample(700, 400, 0, scroll: 0, dialog: mapDialog);
        gui.Sample(700, 400, 0, scroll: 1, dialog: mapDialog);
        gui.Sample(700, 400, 0, scroll: 1, dialog: mapDialog);
        Assert.Equal(1.25f, map.ZoomLevel);
        Assert.Empty(behind.Wheel);
        gui.Sample(700, 400, 0, scroll: 0, dialog: mapDialog);
        gui.Sample(700, 400, 0, scroll: -1, dialog: mapDialog);
        Assert.Equal(1f, map.ZoomLevel);
        Assert.Empty(behind.Wheel);
        Assert.Null(gui.GameplayWheel);
    }

    [Theory]
    [InlineData("focus")]
    [InlineData("tracking")]
    [InlineData("close")]
    public void WorkspaceInterruptionsRequireFreshBumperAndStickInput(string interruption)
    {
        using var gui = new WorkspaceInput();
        var original = OpenStock(typeof(GuiDialogInventory));
        var control = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180), recordOutsideRelease: true);
        gui.Add(original, control);
        var drops = gui.ObserveDrops();
        gui.Focus(true);

        gui.Sample(700, 400, 0, bumper: false, scroll: 0);
        gui.Sample(700, 400, 0, bumper: true, scroll: 1);
        switch (interruption)
        {
            case "focus":
                gui.Focus(false);
                gui.Sample(700, 400, 0, bumper: true, scroll: 1);
                gui.Focus(true);
                break;
            case "tracking": gui.LoseTracking(); break;
            case "close":
                gui.Close(original);
                Assert.Null(gui.Sample(700, 400, 0, bumper: true, scroll: 1));
                break;
        }
        var next = new GuiProbe(ElementBounds.Fixed(1000, 300, 240, 180));
        var nextDialog = OpenStock(typeof(GuiDialogBlockEntityInventory));
        gui.Add(nextDialog, next);
        gui.Sample(1100, 400, 0, bumper: true, scroll: 1, dialog: nextDialog);
        Assert.Equal([(true, 700, 400), (false, -1, -1)], control.Buttons);
        Assert.Equal([1], control.Wheel);
        Assert.Empty(next.Buttons);
        Assert.Empty(next.Wheel);
        Assert.Empty(drops);
        Assert.Null(gui.GameplayWheel);

        gui.Sample(1100, 400, 0, bumper: false, scroll: 0, dialog: nextDialog);
        gui.Sample(1100, 400, 0, bumper: true, scroll: -1, dialog: nextDialog);
        gui.Sample(1100, 400, 0, bumper: false, scroll: 0, dialog: nextDialog);
        Assert.Equal([EnumMouseButton.Right], next.PressButtons);
        Assert.Equal([-1], next.Wheel);
    }

    [Fact]
    public void WorkspaceOnlyRoutesPressesToTheHitPanelIncludingItsStockPadding()
    {
        using var gui = new WorkspaceInput();
        var top = new GuiProbe(ElementBounds.Fixed(610, 300, 160, 180));
        var below = new GuiProbe(ElementBounds.Fixed(610, 300, 500, 180));
        var chest = OpenStock(typeof(GuiDialogBlockEntityInventory));
        var inventory = OpenStock(typeof(GuiDialogInventory));
        gui.Add(chest, top, ElementBounds.Fixed(610, 300, 300, 180));
        gui.Add(inventory, below);

        gui.Click(700, 400, chest);
        gui.Click(850, 400, chest); // Chest padding with the same raster coordinates as an Inventory control.
        gui.Click(850, 400, inventory);

        Assert.Equal([(true, 700, 400), (false, 700, 400)], top.Buttons);
        Assert.Equal([(true, 850, 400), (false, 850, 400)], below.Buttons);
    }

    [Fact]
    public void WorkspaceMapPanDoesNotJumpWhenRayLeavesTheCanvas()
    {
        using var gui = new WorkspaceInput();
        var map = (Vintagestory.GameContent.GuiElementMap)RuntimeHelpers.GetUninitializedObject(
            typeof(Vintagestory.GameContent.GuiElementMap));
        map.Bounds = ElementBounds.Fixed(610, 300, 240, 180);
        map.ZoomLevel = 1;
        map.CurrentBlockViewBounds = new(0, 0, 0, 240, 0, 180);
        gui.Add(new VrDialogWorkspaceTests.FixtureDialog(EnumDialogType.Dialog), map);
        var drops = gui.ObserveDrops();

        gui.Sample(700, 400, 0);
        gui.Sample(700, 400, 1);
        gui.Sample(720, 410, 1);
        Assert.Equal(-10, map.CurrentBlockViewBounds.Z1);
        gui.Sample(720, -50, 1);
        Assert.Equal(-10, map.CurrentBlockViewBounds.Z1);
        gui.Sample(730, 415, 1);
        Assert.Equal(-15, map.CurrentBlockViewBounds.Z1);
        gui.Sample(720, -50, 0);
        Assert.Empty(drops);
        gui.Sample(720, -50, 1);
        Assert.Equal([true], drops);
    }

    [Fact]
    public void FullMapBecomingAMinimapCancelsAHeldGestureWithoutClosingInventory()
    {
        using var gui = new WorkspaceInput();
        var mapDialog = OpenStock(typeof(Vintagestory.GameContent.GuiDialogWorldMap));
        var type = AccessTools.Field(mapDialog.GetType(), "dialogType");
        type.SetValue(mapDialog, EnumDialogType.Dialog);
        var map = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180), recordOutsideRelease: true);
        var inventory = new GuiProbe(ElementBounds.Fixed(1000, 340, 280, 220));
        gui.Add(mapDialog, map, useSingleComposer: false);
        var inventoryDialog = OpenStock(typeof(GuiDialogInventory));
        gui.Add(inventoryDialog, inventory);

        gui.Sample(700, 400, 0, dialog: mapDialog);
        gui.Sample(700, 400, 1, dialog: mapDialog);
        AccessTools.Field(typeof(GuiDialog), "Composers").SetValue(mapDialog, new GuiDialog.DlgComposers(mapDialog));
        var minimap = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180));
        mapDialog.SingleComposer = GuiTarget(minimap).Primary!;
        type.SetValue(mapDialog, EnumDialogType.HUD); // The same open dialog, with no close event.
        Assert.NotNull(gui.Sample(1100, 400, 1, dialog: inventoryDialog)?.Hit);
        Assert.Equal([(true, 700, 400), (false, -1, -1)], map.Buttons);
        Assert.Empty(inventory.Buttons);
        Assert.Empty(minimap.Buttons);
        gui.Sample(1100, 400, 0, dialog: inventoryDialog);
        Assert.Empty(inventory.Buttons);
        gui.Click(1100, 400, inventoryDialog);
        Assert.Equal([(true, 1100, 400), (false, 1100, 400)], inventory.Buttons);
    }

    [Fact]
    public void StockMapFinalizationShowsHoverTextAtTheVrPointerNotTheDesktopCursor()
    {
        using var gui = new WorkspaceInput(trackFocus: true);
        var dialog = OpenStock(typeof(Vintagestory.GameContent.GuiDialogWorldMap));
        AccessTools.Field(dialog.GetType(), "dialogType").SetValue(dialog, EnumDialogType.Dialog);
        var hover = (GuiElementHoverText)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementHoverText));
        hover.Bounds = ElementBounds.Fixed(610, 300, 240, 180);
        gui.Add(dialog, hover);
        dialog.Focus();
        gui.Client.MouseCurrentX = 25;
        gui.Client.MouseCurrentY = 35;
        var visible = AccessTools.Field(typeof(GuiElementHoverText), "visible");

        gui.FinalizeDialog(dialog, 700, 400);
        Assert.True((bool)visible.GetValue(hover)!);
        gui.FinalizeDialog(dialog, 2000, 400);
        Assert.False((bool)visible.GetValue(hover)!);
        Assert.Equal((25, 35), (gui.Client.MouseCurrentX, gui.Client.MouseCurrentY));
        Assert.Equal((1280, 960), (gui.Client.Platform.WindowSize.Width, gui.Client.Platform.WindowSize.Height));
    }

    [Fact]
    public void WorkspaceStockPauseBlocksHoverAndPressesOverInventoryAndOutsideTheCanvas()
    {
        using var gui = new WorkspaceInput();
        var inventory = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180));
        var pauseType = typeof(GuiManager).Assembly.GetType("Vintagestory.Client.NoObf.GuiDialogEscapeMenu", true)!;
        var pause = OpenStock(pauseType);
        var settings = RuntimeHelpers.GetUninitializedObject(typeof(GuiCompositeSettings));
        var capture = AccessTools.Field(typeof(GuiCompositeSettings), "hotkeyCapturer");
        capture.SetValue(settings, RuntimeHelpers.GetUninitializedObject(capture.FieldType));
        AccessTools.Field(pauseType, "gameSettingsMenu").SetValue(pause, settings);
        var pauseControl = new GuiProbe(ElementBounds.Fixed(1000, 340, 280, 220));
        gui.Add(pause, pauseControl, capture: false);
        var inventoryDialog = OpenStock(typeof(GuiDialogInventory));
        gui.Add(inventoryDialog, inventory);
        var drops = gui.ObserveDrops();

        gui.Click(700, 400); // Pause opened since the previous stereo capture.
        gui.Capture(pause);
        Assert.Null(gui.Sample(700, 400, 0, dialog: inventoryDialog)?.Hit);
        gui.Click(700, 400, inventoryDialog);
        gui.Click(2100, 400);
        gui.Click(1100, 400, pause);
        gui.Sample(700, 400, 0, bumper: false, scroll: 0, dialog: inventoryDialog);
        gui.Sample(700, 400, 0, bumper: true, scroll: 1, dialog: inventoryDialog);
        gui.Sample(700, 400, 0, bumper: false, scroll: 0, dialog: inventoryDialog);
        gui.Sample(1100, 400, 0, scroll: 1, dialog: pause);

        Assert.Empty(inventory.Buttons);
        Assert.Null(inventory.Hover);
        Assert.Empty(inventory.Wheel);
        Assert.Empty(drops);
        Assert.Equal([(true, 1100, 400), (false, 1100, 400)], pauseControl.Buttons);
        Assert.Equal([1], pauseControl.Wheel);

        gui.Sample(1100, 400, 1, dialog: pause);
        gui.Close(pause);
        gui.Capture(inventoryDialog);
        gui.Sample(700, 400, 1, dialog: inventoryDialog);
        gui.Sample(700, 400, 0, dialog: inventoryDialog);
        Assert.Empty(inventory.Buttons);
        Assert.Empty(drops);
        gui.Click(700, 400, inventoryDialog);
        Assert.Equal([(true, 700, 400), (false, 700, 400)], inventory.Buttons);
    }

    [Theory]
    [InlineData("tracking")]
    [InlineData("focus")]
    [InlineData("close")]
    public void WorkspaceInterruptionsCleanUpWithoutDroppingOrReusingAHeldPress(string interruption)
    {
        using var gui = new WorkspaceInput();
        var source = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180), recordOutsideRelease: true);
        var destination = new GuiProbe(ElementBounds.Fixed(1000, 340, 280, 220), recordOutsideRelease: true);
        var inventory = OpenStock(typeof(GuiDialogInventory));
        gui.Add(inventory, source);
        var chest = OpenStock(typeof(GuiDialogBlockEntityInventory));
        gui.Add(chest, destination);
        var drops = gui.ObserveDrops();

        gui.Focus(true);
        gui.Sample(700, 400, 0, dialog: inventory);
        gui.Sample(700, 400, 1, dialog: inventory);
        switch (interruption)
        {
            case "tracking": gui.LoseTracking(); break;
            case "focus": gui.Focus(false); gui.Focus(true); break;
            case "close": gui.Close(inventory); break;
        }
        gui.Sample(2100, 400, 1);
        gui.Sample(1100, 400, 1, dialog: chest);
        gui.Sample(1100, 400, 0, dialog: chest);

        Assert.Equal([(true, 700, 400), (false, -1, -1)], source.Buttons);
        Assert.Empty(destination.Buttons);
        Assert.Empty(drops);
        gui.Sample(1100, 400, 1, dialog: chest);
        Assert.Equal([(true, 1100, 400)], destination.Buttons);
    }

    [Fact]
    public void PassiveLoadingAndGameplayDoNotAcceptMenuAimOrTrigger()
    {
        var passive = RuntimeHelpers.GetUninitializedObject(typeof(GuiScreenLoadingGame));
        var gameplay = RuntimeHelpers.GetUninitializedObject(typeof(GuiScreenRunningGame));
        Assert.False(GameInputBridge.AllowsMenuPointer(passive));
        Assert.False(GameInputBridge.AllowsMenuPointer(gameplay));
    }

    private sealed class GuiProbe : GuiElement
    {
        private readonly bool recordOutsideRelease;
        internal GuiProbe(ElementBounds? bounds = null, bool recordOutsideRelease = false)
            : base(null!, bounds ?? ElementBounds.Fixed(0, 0, 1, 1)) =>
            this.recordOutsideRelease = recordOutsideRelease;
        internal readonly List<(bool Down, int X, int Y)> Buttons = [];
        internal readonly List<EnumMouseButton> PressButtons = [];
        internal readonly List<EnumMouseButton> ReleaseButtons = [];
        internal readonly List<int> Wheel = [];
        internal (int X, int Y)? Hover;
        internal float DrawTime;
        public override void RenderInteractiveElements(float deltaTime) => DrawTime += deltaTime;
        public override void OnMouseDown(ICoreClientAPI api, MouseEvent e)
        {
            if (Bounds.ParentBounds != null && !Bounds.PointInside(e.X, e.Y)) return;
            Buttons.Add((true, e.X, e.Y));
            PressButtons.Add(e.Button);
            e.Handled = true;
        }
        public override void OnMouseUp(ICoreClientAPI api, MouseEvent e)
        {
            if (recordOutsideRelease || Bounds.ParentBounds == null || Bounds.PointInside(e.X, e.Y))
            {
                Buttons.Add((false, e.X, e.Y));
                ReleaseButtons.Add(e.Button);
            }
        }
        public override void OnMouseMove(ICoreClientAPI api, MouseEvent e) => Hover = (e.X, e.Y);
        public override void OnMouseWheel(ICoreClientAPI api, MouseWheelEventArgs e)
        {
            Wheel.Add(e.delta);
            e.SetHandled();
        }
    }

    private static GameInputBridge.MenuTarget GuiTarget(GuiElement probe, ICoreClientAPI? api = null, ElementBounds? bounds = null)
    {
        var composer = (GuiComposer)RuntimeHelpers.GetUninitializedObject(typeof(GuiComposer));
        composer.Api = api!;
        composer.Composed = composer.Enabled = true;
        if (bounds != null)
        {
            bounds.ParentBounds = ElementBounds.Empty;
            float scale = RuntimeEnv.GUIScale;
            RuntimeEnv.GUIScale = 1;
            try { bounds.CalcWorldBounds(); }
            finally { RuntimeEnv.GUIScale = scale; }
            AccessTools.Field(typeof(GuiComposer), "bounds").SetValue(composer, bounds);
        }
        typeof(GuiComposer).GetField("interactiveElements", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(composer, new Dictionary<string, GuiElement> { ["probe"] = probe });
        return new(composer, composer);
    }

    public class WorldListApiStub : DispatchProxy
    {
        internal int X = 800;
        internal int Y = 450;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Input" => Input(),
            "get_Gui" => Create<IGuiAPI, WorldListApiStub>(),
            "get_MouseX" => X,
            "get_MouseY" => Y,
            "PlaySound" => null,
            _ => throw new NotSupportedException(method?.Name),
        };

        private IInputAPI Input()
        {
            var input = Create<IInputAPI, WorldListApiStub>();
            var stub = (WorldListApiStub)(object)input;
            (stub.X, stub.Y) = (X, Y);
            return input;
        }
    }

    public class WorkspaceApi : DispatchProxy
    {
        internal ClientMain Client = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Input" => Input(),
            "get_Render" => Create<IRenderAPI, WorkspaceApi>(),
            "get_FrameWidth" => 0,
            "CheckGlError" => null,
            "get_MouseX" => Client.MouseCurrentX,
            "get_MouseY" => Client.MouseCurrentY,
            _ => throw new NotSupportedException(method?.Name),
        };

        private IInputAPI Input()
        {
            var input = Create<IInputAPI, WorkspaceApi>();
            ((WorkspaceApi)(object)input).Client = Client;
            return input;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StockWorldRowActivatesOnTriggerReleaseOnlyWhenPressed(bool pressOnRow)
    {
        var fixture = new Fixture();
        var api = DispatchProxy.Create<ICoreClientAPI, WorldListApiStub>();
        var root = new ElementBounds { ParentBounds = ElementBounds.Empty, absInnerWidth = 1600, absInnerHeight = 900 };
        var rowBounds = new ElementBounds
        {
            ParentBounds = root, absFixedX = 600, absFixedY = 400, absInnerWidth = 400, absInnerHeight = 100,
        };
        var cell = (GuiElementMainMenuCell)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementMainMenuCell));
        cell.Bounds = rowBounds;
        AccessTools.Field(typeof(GuiElement), "api").SetValue(cell, api);
        var activations = new List<int>();
        cell.OnMouseDownOnCellLeft = activations.Add;
        var list = new GuiElementCellList<SavegameCellEntry>(api, rowBounds, (_, _) => cell);
        list.elementCells.Add(cell);
        AccessTools.Field(typeof(GuiElementCellList<SavegameCellEntry>), "visibleCells")
            .SetValue(list, new List<IGuiElementCell> { cell });

        var target = GuiTarget(list, api);
        var centre = (Vector3.Zero, Quaternion.Identity);
        var miss = (new Vector3(0, .6f, 0), Quaternion.Identity);
        VrMenuPanelGeometry panel = new(centre, (1600, 900));
        var harmony = new Harmony("vulkanstory.tests.world-list-pointer");
        try
        {
            foreach (var (method, prefix) in MenuGuiPointer.Bindings())
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(MenuGuiPointer), prefix));
            fixture.Input.UpdateMenuPointer(target, centre, panel, leftTrigger: 0);
            fixture.Input.UpdateMenuPointer(target, pressOnRow ? centre : miss, panel, leftTrigger: 1);
            Assert.Empty(activations);
            fixture.Input.UpdateMenuPointer(target, centre, panel, leftTrigger: 0);
            Assert.Equal(pressOnRow ? [0] : Array.Empty<int>(), activations);
            Assert.Empty(fixture.Probe.Buttons);
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    [Fact]
    public void StockMenuRowKeepsItsMainAndEditPressesSeparate()
    {
        var fixture = new Fixture();
        var api = DispatchProxy.Create<ICoreClientAPI, WorldListApiStub>();
        var cursor = (WorldListApiStub)(object)api;
        var root = new ElementBounds { ParentBounds = ElementBounds.Empty, absInnerWidth = 1600, absInnerHeight = 900 };
        var bounds = new ElementBounds
        {
            ParentBounds = root, absFixedX = 600, absFixedY = 400, absInnerWidth = 400, absInnerHeight = 100,
        };
        var cell = (GuiElementMainMenuCell)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementMainMenuCell));
        cell.Bounds = bounds;
        cell.ShowModifyIcons = true;
        AccessTools.Field(typeof(GuiElement), "api").SetValue(cell, api);
        var activations = new List<string>();
        cell.OnMouseDownOnCellLeft = index => activations.Add($"Main {index}");
        cell.OnMouseDownOnCellRight = index => activations.Add($"Edit {index}");
        var list = new GuiElementCellList<SavegameCellEntry>(api, bounds, (_, _) => cell);
        list.elementCells.Add(cell);
        var visible = new List<IGuiElementCell> { cell };
        AccessTools.Field(typeof(GuiElementCellList<SavegameCellEntry>), "visibleCells").SetValue(list, visible);
        var tooltip = (GuiElementHoverText)RuntimeHelpers.GetUninitializedObject(typeof(GuiElementHoverText));
        tooltip.Bounds = bounds;
        var target = GuiTarget(list, api) with { MenuCellDepth = true };
        AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder")
            .SetValue(target.Primary, new List<GuiElement> { list, tooltip });
        VrMenuPanelGeometry panel = new((Vector3.Zero, Quaternion.Identity), (1600, 900), Shape: VrMenuPanelShape.Flat);
        var harmony = new Harmony("vulkanstory.tests.world-list-actions");
        float scale = RuntimeEnv.GUIScale;
        try
        {
            RuntimeEnv.GUIScale = 1;
            foreach (var (method, prefix) in MenuGuiPointer.Bindings())
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(MenuGuiPointer), prefix));

            Sample(960, 0);
            Sample(960, 1);
            Assert.Equal((cell, false), fixture.Input.PressedMenuCell);
            Sample(960, 0);
            Sample(961, 1);
            Assert.Equal((cell, true), fixture.Input.PressedMenuCell);
            Sample(961, 0);
            Assert.Equal(["Main 0", "Edit 0"], activations);

            Sample(960, 1);
            Sample(961, 0); // Moving over Edit cannot turn a Main press into an Edit click.
            Sample(961, 1);
            visible.Clear(); // Filtering while held must not leave a stale active row.
            Sample(961, 0);
            Assert.Equal(["Main 0", "Edit 0"], activations);
            Assert.Null(fixture.Input.PressedMenuCell);

            visible.Add(cell);
            target = target with { MenuCellDepth = false };
            Sample(960, 0);
            Sample(960, 1);
            Assert.Null(fixture.Input.PressedMenuCell);
            Sample(961, 0);
            Assert.Equal(["Main 0", "Edit 0", "Edit 0"], activations);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            RuntimeEnv.GUIScale = scale;
        }

        void Sample(int x, float trigger)
        {
            cursor.X = x;
            var position = panel.SurfacePoint((x + .5f) / 1600, (cursor.Y + .5f) / 900);
            fixture.Input.UpdateMenuPointer(target, (position with { Z = 0 }, Quaternion.Identity), panel, trigger);
        }
    }

    [Fact]
    public void WorkspaceOutsidePressReachesStockDropHandlerButOutsideReleaseDoesNot()
    {
        using var gui = new WorkspaceInput();
        var dialog = new VrDialogWorkspaceTests.FixtureDialog(EnumDialogType.Dialog);
        var slot = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180));
        gui.Add(dialog, slot);
        var drops = gui.ObserveDrops();

        gui.Sample(700, 400, 0);
        gui.Sample(700, 400, 1);
        Assert.Null(gui.Sample(900, 400, 1)?.Hit);
        gui.Sample(900, 400, 0);
        Assert.Empty(drops);
        gui.Sample(900, 400, 1);
        Assert.Equal([true], drops);
    }

    public class DropApi : DispatchProxy
    {
        internal List<GuiDialog> Dialogs = [];
        private readonly ClientPlayer player = MakePlayer();

        private static ClientPlayer MakePlayer()
        {
            var player = (ClientPlayer)RuntimeHelpers.GetUninitializedObject(typeof(ClientPlayer));
            AccessTools.Field(typeof(ClientPlayer), "inventoryMgr").SetValue(player,
                RuntimeHelpers.GetUninitializedObject(typeof(ClientPlayerInventoryManager)));
            return player;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Gui" => Forward<IGuiAPI>(),
            "get_OpenedGuis" => Dialogs,
            "get_World" => Forward<IClientWorldAccessor>(),
            "get_Player" => player,
            _ => throw new NotSupportedException(method?.Name)
        };

        private T Forward<T>() where T : class
        {
            var proxy = Create<T, DropApi>();
            ((DropApi)(object)proxy).Dialogs = Dialogs;
            return proxy;
        }
    }

    private static List<bool>? DropRequests;
    private static bool ObserveDrop(bool fullStack, ref bool __result)
    {
        DropRequests!.Add(fullStack);
        __result = true;
        return false;
    }

    private sealed class WorkspaceInput : IDisposable
    {
        private readonly Fixture fixture = new();
        private readonly Harmony harmony = new("vulkanstory.tests.workspace-input");
        internal readonly ClientMain Client = (ClientMain)RuntimeHelpers.GetUninitializedObject(typeof(ClientMain));
        private readonly VrDialogWorkspace workspace = new();
        private readonly VrMenuPanels panels;
        private readonly GameInputBridge.MenuTarget target;
        private readonly List<GuiDialog> opened = [];
        private VrMenuPanelGeometry lastGeometry;

        internal WorkspaceInput(bool trackFocus = false)
        {
            AccessTools.Field(typeof(ClientPlatformWindows), "windowsize").SetValue(fixture.Platform, new Vintagestory.API.MathTools.Size2i(1280, 960));
            Client.Platform = fixture.Platform;
            AccessTools.Field(typeof(ClientMain), "LoadedGuis").SetValue(Client, new List<GuiDialog>());
            AccessTools.Field(typeof(ClientMain), "OpenedGuis").SetValue(Client, opened);
            var manager = (GuiManager)RuntimeHelpers.GetUninitializedObject(typeof(GuiManager));
            AccessTools.Field(typeof(ClientSystem), "game").SetValue(manager, Client);
            AccessTools.Field(typeof(GuiManager), "ignoreFocusEvents").SetValue(manager, !trackFocus);
            target = new(workspace, null, World: new(manager, workspace));
            var device = (VulkanStory.Render.Vulkan.VulkanDevice)RuntimeHelpers.GetUninitializedObject(
                typeof(VulkanStory.Render.Vulkan.VulkanDevice));
            panels = new(device, null!, fixture.Input, null!, VrMenuPanelCatalog.Stock);
            AccessTools.Field(typeof(VrMenuPanels), "workspace").SetValue(panels, workspace);
            VrWorldDialogHooks.Validate();
            VrWorldDialogHooks.Install(harmony);
        }

        internal void Add(GuiDialog dialog, GuiElement control, ElementBounds? padding = null, bool capture = true,
            bool useSingleComposer = true)
        {
            var api = DispatchProxy.Create<ICoreClientAPI, WorkspaceApi>();
            ((WorkspaceApi)(object)api).Client = Client;
            AccessTools.Field(typeof(GuiDialog), "capi").SetValue(dialog, api);
            if (padding != null) _ = GuiTarget(control, api, control.Bounds);
            var composer = GuiTarget(control, api, padding ?? control.Bounds).Primary!;
            if (useSingleComposer) dialog.SingleComposer = composer;
            else dialog.Composers["test"] = composer;
            if (control is GuiElementHoverText)
                AccessTools.Field(typeof(GuiComposer), "interactiveElements").SetValue(composer,
                    new Dictionary<string, GuiElement> { ["hoverText"] = control });
            Client.RegisterDialog(dialog);
            opened.Add(dialog);
            if (capture) Capture(dialog);
        }

        internal void Capture(GuiDialog dialog)
        {
            var eye = new VulkanStory.Render.Vulkan.Vr.OpenXrEyeView { Orientation = Quaternion.Identity };
            if (dialog.CaptureAllInputs()) workspace.SetModal(target.World!.Value.ModalDialog);
            workspace.Capture(dialog, eye, eye, Quaternion.Identity);
            // These cases exercise stock dispatch against the settled row.
            workspace.Arrange(eye, eye, Quaternion.Identity, .15f);
            lastGeometry = workspace.Geometry!.Value;
        }

        internal MouseWheelEventArgs? GameplayWheel => fixture.Probe.Wheel;
        internal void WarpCursor() => fixture.Input.NoteGamepadCursorWarp(0, 0);

        internal void FinalizeDialog(GuiDialog dialog, int x, int y)
        {
            var hit = lastGeometry.Hit(RayOrigin(x, y), -Vector3.UnitZ);
            AccessTools.Field(typeof(VrMenuPanels), "menuRay").SetValue(panels,
                new GameInputBridge.MenuRay(Vector3.Zero, -Vector3.UnitZ, hit?.Position, hit?.Uv, dialog));
            panels.FinalizeWorldDialog(Client, dialog, 0.01f);
        }

        internal GameInputBridge.MenuRay? Sample(int x, int y, float trigger, bool? bumper = null, float? scroll = null,
            GuiDialog? dialog = null) =>
            fixture.Input.UpdateMenuPointer(target, (RayOrigin(x, y, dialog), Quaternion.Identity),
                workspace.ViewGeometry ?? lastGeometry, trigger, bumper, scroll, 1f / 90);

        private Vector3 RayOrigin(int x, int y, GuiDialog? dialog = null)
        {
            var geometry = (dialog == null ? workspace.Geometry : workspace.GeometryFor(dialog)) ?? lastGeometry;
            var point = geometry.SurfacePoint((x + .5f) / geometry.Extent.Width,
                (y + .5f) / geometry.Extent.Height) + geometry.Offset;
            return new(point.X, point.Y, 0);
        }

        internal void Click(int x, int y, GuiDialog? dialog = null)
        {
            Sample(x, y, 0, dialog: dialog);
            Sample(x, y, 1, dialog: dialog);
            Sample(x, y, 0, dialog: dialog);
        }

        internal void LoseTracking() => fixture.Input.UpdateMenuPointer(target, null, workspace.Geometry!.Value, null);
        internal void Focus(bool focused) => fixture.Input.ObserveMenuXrFocus(focused);

        internal void Close(GuiDialog dialog)
        {
            AccessTools.Field(typeof(GuiDialog), "opened").SetValue(dialog, false);
            opened.Remove(dialog);
            panels.CloseDialog(dialog);
        }

        internal List<bool> ObserveDrops()
        {
            var stockDrop = OpenStock(typeof(HudDropItem));
            var api = DispatchProxy.Create<ICoreClientAPI, DropApi>();
            ((DropApi)(object)api).Dialogs = opened;
            AccessTools.Field(typeof(GuiDialog), "capi").SetValue(stockDrop, api);
            Client.RegisterDialog(stockDrop);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayerInventoryManager), nameof(IPlayerInventoryManager.DropMouseSlotItems)),
                prefix: new HarmonyMethod(typeof(InputArbitrationTests), nameof(ObserveDrop)));
            return DropRequests = [];
        }

        public void Dispose()
        {
            harmony.UnpatchAll(harmony.Id);
            DropRequests = null;
        }
    }

    [Fact]
    public void WorkspacePointerHoversAndClicksAtTheEdgeOfASecondaryGuiSection()
    {
        var fixture = new Fixture();
        AccessTools.Field(typeof(ClientPlatformWindows), "windowsize").SetValue(fixture.Platform, new Vintagestory.API.MathTools.Size2i(1280, 960));
        var dialog = new VrDialogWorkspaceTests.FixtureDialog(EnumDialogType.Dialog);
        var hud = new VrDialogWorkspaceTests.FixtureDialog(EnumDialogType.HUD);
        var client = (ClientMain)RuntimeHelpers.GetUninitializedObject(typeof(ClientMain));
        client.Platform = fixture.Platform;
        AccessTools.Field(typeof(ClientMain), "LoadedGuis").SetValue(client, new List<GuiDialog> { hud, dialog });
        AccessTools.Field(typeof(ClientMain), "OpenedGuis").SetValue(client, new List<GuiDialog> { hud, dialog });
        var manager = (GuiManager)RuntimeHelpers.GetUninitializedObject(typeof(GuiManager));
        AccessTools.Field(typeof(ClientSystem), "game").SetValue(manager, client);
        AccessTools.Field(typeof(GuiManager), "ignoreFocusEvents").SetValue(manager, true);
        var first = new GuiProbe(ElementBounds.Fixed(610, 300, 240, 180));
        var second = new GuiProbe(ElementBounds.Fixed(1000, 340, 280, 220));
        var api = DispatchProxy.Create<ICoreClientAPI, WorldListApiStub>();
        dialog.Composers["first"] = Section(first);
        dialog.Composers["second"] = Section(second);
        var workspace = new VrDialogWorkspace();
        var eye = new VulkanStory.Render.Vulkan.Vr.OpenXrEyeView { Orientation = Quaternion.Identity };
        workspace.Capture(dialog, eye, eye, Quaternion.Identity);
        var panel = workspace.Geometry!.Value;
        var target = new GameInputBridge.MenuTarget(workspace, null, World: new(manager, workspace));
        var harmony = new Harmony("vulkanstory.tests.dialog-dispatch");
        try
        {
            VrWorldDialogHooks.Validate();
            VrWorldDialogHooks.Install(harmony);
            workspace.Dispatch(dialog, .25f, (item, dt) => item.OnRenderGUI(dt));
            Assert.Equal(.25f, first.DrawTime);
            Assert.Equal(.25f, second.DrawTime);
            // From the union centre (945, 430), aim at the first pixel inside section two.
            var aim = (new Vector3(.069375f, -.088125f, 0), Quaternion.Identity);
            Assert.NotNull(fixture.Input.UpdateMenuPointer(target, aim, panel, leftTrigger: 0)?.Hit);
            fixture.Input.UpdateMenuPointer(target, aim, panel, leftTrigger: 1);
            fixture.Input.UpdateMenuPointer(target, aim, panel, leftTrigger: 0);
            Assert.Equal((1000, 500), second.Hover);
            Assert.Equal(new[] { (true, 1000, 500), (false, 1000, 500) }, second.Buttons);
            Assert.Empty(first.Buttons);
            Assert.Empty(fixture.Probe.Buttons);
            Assert.Equal((1280, 960), (client.Platform.WindowSize.Width, client.Platform.WindowSize.Height));
        }
        finally { harmony.UnpatchAll(harmony.Id); }

        GuiComposer Section(GuiProbe probe)
        {
            var section = GuiTarget(probe, api, probe.Bounds).Primary!;
            section.OnlyDynamic();
            AccessTools.Field(typeof(GuiComposer), "interactiveElementsInDrawOrder")
                .SetValue(section, new List<GuiElement> { probe });
            return section;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PanelGeometryUsesTheSameDimensionsForDrawingAndHitTesting(bool flat)
    {
        var shape = flat ? VrMenuPanelShape.Flat : VrMenuPanelShape.Cylinder;
        var layout = new VrMenuPanelLayout(shape, 1.8f, 1.3f, VrMenuPanelAnchor.OnOpen,
            Height: .75f, Radius: 2.7f, X: -.2f, Y: .3f);
        var panel = layout.Place((Vector3.Zero, Quaternion.Identity), (1600, 900));
        var surface = Vector3.Transform(panel.SurfacePoint(.75f, .3f), panel.PanelTransform);
        var hit = panel.Hit(new(surface.X, surface.Y, 0), -Vector3.UnitZ);
        Assert.True(hit.HasValue);
        Assert.InRange(Vector3.Distance(surface, hit.Value.Position), 0, .00001f);
        Assert.InRange(Vector2.Distance(new(.75f, .3f), hit.Value.Uv), 0, .00001f);
    }

    [Fact]
    public void TransparentDialogMarginsUseAnUnterminatedRayWithoutAMarker()
    {
        var f = new Fixture();
        var target = GuiTarget(new GuiProbe());
        var anchor = (Vector3.Zero, Quaternion.Identity);
        var layout = VrMenuPanelCatalog.DefaultFrontEnd with { Distance = 1 };
        var fullRaster = layout.Place(anchor, (1600, 900));
        var dialog = fullRaster with { RasterHitBounds = (600, 300, 1000, 600) };
        var margin = (new Vector3(.65f, 0, 0), Quaternion.Identity);

        var centreRay = f.Input.UpdateMenuPointer(target, anchor, dialog, leftTrigger: 0);
        Assert.NotNull(centreRay!.Value.Hit);
        Assert.Equal(new Vector2(.5f, .5f), centreRay.Value.PanelUv);
        Assert.NotNull(f.Input.UpdateMenuPointer(target, margin, fullRaster, leftTrigger: 0)!.Value.Hit);
        var marginRay = f.Input.UpdateMenuPointer(target, margin, dialog, leftTrigger: 0);
        Assert.NotNull(marginRay);
        Assert.Null(marginRay.Value.Hit);
        Assert.Null(marginRay.Value.PanelUv);
    }

    [Fact]
    public void FreshLeftSqueezeReclaimsCursorAndReleasesAtTheDraggedPosition()
    {
        var f = new Fixture();
        var gui = new GuiProbe();
        var target = GuiTarget(gui);
        var center = (Vector3.Zero, Quaternion.Identity);
        VrMenuPanelGeometry panel = new(center, (1600, 900));
        var right = (new Vector3(.25f, 0, 0), Quaternion.Identity);
        f.Input.UpdateMenuPointer(target, center, panel, leftTrigger: 0);
        f.Input.InjectPhysicalMouseMotion(22, 25, 4, 0);
        f.Input.UpdateMenuPointer(target, center, panel, leftTrigger: 1);
        f.Input.UpdateMenuPointer(target, right, panel, leftTrigger: 1);
        Assert.Equal((960, 450), gui.Hover);
        Assert.Equal(new[] { (true, 800, 450) }, gui.Buttons);
        f.Input.UpdateMenuPointer(target, right, panel, leftTrigger: 0);
        Assert.Equal(new[] { (true, 800, 450), (false, 960, 450) }, gui.Buttons);
        Assert.Empty(f.Probe.Buttons);
        Assert.Equal((22, 25), f.Probe.Hover);
    }

    [Fact]
    public void OffPanelSqueezeCannotStartADragAndOffPanelReleaseEndsOne()
    {
        var f = new Fixture();
        var gui = new GuiProbe();
        var target = GuiTarget(gui);
        var center = (Vector3.Zero, Quaternion.Identity);
        var miss = (new Vector3(0, 3, 0), Quaternion.Identity);
        void Sample((Vector3, Quaternion) aim, float trigger) =>
            f.Input.UpdateMenuPointer(target, aim, new(center, (1600, 900)), trigger);

        Sample(miss, 0);
        Sample(miss, 1);
        Sample(center, 1);
        Sample(center, 0);
        Assert.Empty(gui.Buttons);
        Sample(center, 1);
        Sample(miss, 1);
        Assert.Single(gui.Buttons);
        Sample(miss, 0);
        Assert.Equal(new[] { (true, 800, 450), (false, -1, -1) }, gui.Buttons);
        Sample(center, 0);
        Assert.Equal(2, gui.Buttons.Count);
        Assert.Empty(f.Probe.Buttons);
    }

    [Theory]
    [InlineData("aim")]
    [InlineData("trigger")]
    [InlineData("screen")]
    [InlineData("panel")]
    [InlineData("mouse")]
    [InlineData("gamepad")]
    [InlineData("focus")]
    public void InterruptedTriggerCannotClickUntilReleasedAndSqueezedAgain(string interruption)
    {
        var f = new Fixture();
        var gui = new GuiProbe();
        var original = gui;
        var target = GuiTarget(gui);
        var center = (Vector3.Zero, Quaternion.Identity);
        VrMenuPanelGeometry panel = new(center, (1600, 900));
        void Sample(float trigger) => f.Input.UpdateMenuPointer(target, center, panel, trigger);
        Sample(0);
        Sample(1);
        switch (interruption)
        {
            case "aim": f.Input.UpdateMenuPointer(target, null, panel, 1); break;
            case "trigger": f.Input.UpdateMenuPointer(target, center, panel, null); break;
            case "screen": gui = new(); target = GuiTarget(gui); Sample(1); break;
            case "panel": f.Input.EndMenuPointer(); break;
            case "mouse": f.Input.InjectPhysicalMouseMotion(22, 25, 4, 0); break;
            case "gamepad": f.Input.InjectControllerMouseMotion(22, 25, 4, 0); break;
            case "focus": f.Input.ObserveMenuXrFocus(true); f.Input.ObserveMenuXrFocus(false);
                f.Input.ObserveMenuXrFocus(true); break;
        }
        Sample(1);
        if (interruption is "mouse" or "gamepad") Assert.Equal((22, 25), f.Probe.Hover);
        Sample(0);
        Assert.Equal(new[] { (true, 800, 450), (false, -1, -1) }, original.Buttons);
        if (interruption == "screen") Assert.Empty(gui.Buttons);
        gui.Buttons.Clear();
        Sample(1);
        Sample(0);
        Assert.Equal(new[] { (true, 800, 450), (false, 800, 450) }, gui.Buttons);
        Assert.Empty(f.Probe.Buttons);
    }

    [Theory]
    [InlineData(1600, 900)]
    [InlineData(800, 1000)]
    public void MenuAimHoversDrawableCenterAndClearsOnMiss(int width, int height)
    {
        var f = new Fixture();
        var gui = new GuiProbe();
        var target = GuiTarget(gui);
        VrMenuPanelGeometry panel = new((Vector3.Zero, Quaternion.Identity), (width, height), Vector3.UnitZ);
        var aim = (Position: new Vector3(0, 0, -.5f), Orientation: Quaternion.Identity);
        Assert.Equal(new Vector3(0, 0, -1), f.Input.UpdateMenuPointer(target, aim, panel, null)?.Hit);
        Assert.Equal((width / 2, height / 2), gui.Hover);
        Assert.Null(f.Input.UpdateMenuPointer(target, (new Vector3(0, 3, -.5f), aim.Orientation), panel, null)?.Hit);
        Assert.Equal((-1, -1), gui.Hover);
        Assert.Empty(f.Probe.Events);
    }

    [Theory]
    [InlineData(false, 1600, 900, 1520, 90)]
    [InlineData(true, 800, 1000, 760, 100)]
    public void DeliberateTraditionalInputKeepsCursorUntilReaimNearPanelEdge(
        bool gamepad, int width, int height, int edgeX, int edgeY)
    {
        var f = new Fixture();
        var gui = new GuiProbe();
        var target = GuiTarget(gui);
        var anchor = (new Vector3(4, 1, 2), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));
        VrMenuPanelGeometry panel = new(anchor, (width, height));
        var center = (anchor.Item1, anchor.Item2);
        Assert.NotNull(f.Input.UpdateMenuPointer(target, center, panel, null)?.Hit);
        if (gamepad) f.Input.InjectControllerMouseMotion(22, 25, 4, 0);
        else f.Input.InjectPhysicalMouseMotion(22, 25, 4, 0);
        Assert.Null(f.Input.UpdateMenuPointer(target, (center.Item1 + new Vector3(0, .002f, 0), center.Item2),
            panel, null));
        Assert.Equal((22, 25), f.Probe.Hover);
        // Parallel ray, at 0.5625 radians to the right and 40% of the height above center.
        var edge = (new Vector3(4, 1 + (width > height ? .56251f : 1.25001f), .93338f),
            anchor.Item2);
        Assert.NotNull(f.Input.UpdateMenuPointer(target, edge, panel, null)?.Hit);
        Assert.InRange(gui.Hover!.Value.X, edgeX - 1, edgeX + 1);
        Assert.InRange(gui.Hover!.Value.Y, edgeY - 1, edgeY + 1);
        Assert.Null(f.Input.UpdateMenuPointer(target, null, panel, null));
        Assert.Equal((-1, -1), gui.Hover);
        Assert.Empty(f.Probe.Events);
    }

    /// <summary>CPU input state initialized without the original platform constructor's native screen discovery.</summary>
    private sealed class Fixture
    {
        internal readonly ClientPlatformWindows Platform;
        internal readonly GamePlatformBindings Bindings;
        internal readonly GameInputBridge Input;
        internal readonly Probe Probe = new();
        internal int PhysicalActivity;
        internal float WheelSensitivity = 1.25f;
        internal readonly List<bool> Focus = new();

        internal Fixture()
        {
            // Bypass the platform constructor's native screen discovery. Only
            // input state is initialized; frame/close delegates are never called.
            Platform = (ClientPlatformWindows)RuntimeHelpers.GetUninitializedObject(typeof(ClientPlatformWindows));
            Platform.keyEventHandlers = [Probe];
            Platform.mouseEventHandlers = [Probe];
            Set("uptimeStopWatch", new Stopwatch());
            Set("focusChangedDelegates", new List<ClientPlatformAbstract.OnFocusChanged> { Focus.Add });
            Bindings = new GamePlatformBindings(Platform);
            Input = new GameInputBridge(Platform, Bindings, () => PhysicalActivity++, () => (18, 25),
                () => WheelSensitivity);
        }

        private void Set(string name, object value) => typeof(ClientPlatformWindows)
            .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(Platform, value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EitherKeySourceCanReleaseWithoutReleasingTheOther(bool controllerFirst)
    {
        var f = new Fixture();
        var key = new KeyEvent { KeyCode = (int)GlKeys.W };
        if (controllerFirst)
        {
            f.Input.InjectControllerKey(key, true);
            f.Input.InjectPhysicalKey(key, true);
            f.Input.InjectControllerKey(key, false);
            f.Input.InjectPhysicalKey(key, false);
        }
        else
        {
            f.Input.InjectPhysicalKey(key, true);
            f.Input.InjectControllerKey(key, true);
            f.Input.InjectPhysicalKey(key, false);
            f.Input.InjectControllerKey(key, false);
        }
        Assert.Equal(new[] { "key-down:" + (int)GlKeys.W, "key-up:" + (int)GlKeys.W }, f.Probe.Events);
    }

    [Fact]
    public void ControllerActionsSharingAKeyReleaseAfterTheLastAction()
    {
        var f = new Fixture();
        var key = new KeyEvent { KeyCode = (int)GlKeys.W };
        f.Input.InjectControllerKey(key, true);
        f.Input.InjectControllerKey(key, true);
        f.Input.InjectControllerKey(key, false);
        Assert.Single(f.Probe.Events);
        f.Input.InjectControllerKey(key, false);
        Assert.Equal(2, f.Probe.Events.Count);
        Assert.Equal("key-up:" + (int)GlKeys.W, f.Probe.Events[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TouchReleasePreservesPhysicalAndControllerMouseHolds(bool touchFirst)
    {
        var f = new Fixture();
        if (touchFirst) f.Input.InjectTouchMouseButton(EnumMouseButton.Left, true, 18, 25);
        f.Input.InjectPhysicalMouseButton(EnumMouseButton.Left, true, 18, 25);
        f.Input.InjectControllerMouseButton(EnumMouseButton.Left, true);
        if (!touchFirst) f.Input.InjectTouchMouseButton(EnumMouseButton.Left, true, 18, 25);
        f.Input.InjectTouchMouseButton(EnumMouseButton.Left, false, 18, 25);
        f.Input.InjectPhysicalMouseButton(EnumMouseButton.Left, false, 18, 25);
        Assert.Equal(new[] { "mouse-down:Left" }, f.Probe.Events);
        f.Input.InjectControllerMouseButton(EnumMouseButton.Left, false);
        Assert.Equal(new[] { "mouse-down:Left", "mouse-up:Left" }, f.Probe.Events);
        Assert.Equal(18, f.Bindings.MouseX);
        Assert.Equal(25, f.Bindings.MouseY);
    }

    [Fact]
    public void FocusLossAndControllerCleanupDeliverOneFinalRelease()
    {
        var f = new Fixture();
        var key = new KeyEvent { KeyCode = (int)GlKeys.W };
        f.Input.InjectPhysicalKey(key, true);
        f.Input.InjectControllerKey(key, true);
        f.Input.InjectControllerKey(key, true);
        f.Input.InjectPhysicalFocusChanged(false);
        Assert.Single(f.Probe.Events);
        Assert.False(f.Input.PhysicalMovementHeld((int)GlKeys.W, 0, 0, 0));
        f.Input.ReleaseControllers();
        f.Input.ReleaseControllers();
        Assert.Equal(new[] { "key-down:" + (int)GlKeys.W, "key-up:" + (int)GlKeys.W }, f.Probe.Events);
        Assert.Equal(new[] { false }, f.Focus);
    }

    [Fact]
    public void PhysicalActivityAndTextRemainIndependentOfControllerCursorMotion()
    {
        var f = new Fixture();
        f.Input.InjectControllerMouseMotion(20, 20, 2, 2);
        Assert.Equal(0, f.PhysicalActivity);
        f.Input.InjectPhysicalMouseMotion(22, 22, 2, 2);
        Assert.Equal(1, f.PhysicalActivity);
        f.Input.InjectPhysicalText("é");
        Assert.Equal(new[] { "text:é" }, f.Probe.Events);
        Assert.Equal(22, f.Bindings.MouseX);
    }

    [Fact]
    public void WheelAccumulatesOnceForMultipleHandlers()
    {
        var f = new Fixture();
        var second = new Probe();
        f.Platform.mouseEventHandlers.Add(second);
        f.Input.InjectPhysicalMouseWheel(2, 18, 25);
        float expected = 2 * f.WheelSensitivity;
        Assert.Equal(expected, f.Bindings.Wheel);
        Assert.Equal(expected, f.Probe.Wheel!.valuePrecise);
        Assert.Equal(expected, second.Wheel!.valuePrecise);
        f.Input.InjectPhysicalMouseWheel(-1, 18, 25);
        Assert.Equal(f.WheelSensitivity, f.Bindings.Wheel);
        // A setting change is observed by the next event without recreating input.
        f.WheelSensitivity = 0.5f;
        f.Input.InjectPhysicalMouseWheel(2, 18, 25);
        Assert.Equal(2.25f, f.Bindings.Wheel);
        Assert.Equal(1f, second.Wheel!.deltaPrecise);
    }

    [Fact]
    public void SecondaryKeyHistoryUsesOriginalFieldsAndEachHandlerGetsItsOwnEvent()
    {
        var f = new Fixture();
        var second = new Probe();
        f.Platform.keyEventHandlers.Add(second);
        f.Bindings.LastKeyUpMs = 0;
        f.Bindings.LastKeyUpKey = (int)GlKeys.A;
        f.Input.InjectPhysicalKey(new KeyEvent { KeyCode = (int)GlKeys.W, ShiftPressed = true }, true);
        Assert.Equal((int)GlKeys.A, f.Probe.LastKey!.KeyCode2);
        Assert.True(f.Probe.LastKey.ShiftPressed);
        Assert.NotSame(f.Probe.LastKey, second.LastKey);
    }
}
