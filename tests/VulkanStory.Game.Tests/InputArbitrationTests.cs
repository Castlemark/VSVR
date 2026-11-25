using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;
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
    public void PassiveLoadingAndGameplayDoNotAcceptMenuAimOrTrigger()
    {
        var f = new Fixture();
        var cancel = RuntimeHelpers.GetUninitializedObject(
            typeof(GuiScreen).Assembly.GetType("Vintagestory.Client.GuiScreenConnectingToServer", throwOnError: true)!);
        var error = RuntimeHelpers.GetUninitializedObject(typeof(GuiScreenDisconnected));
        var passive = RuntimeHelpers.GetUninitializedObject(typeof(GuiScreenLoadingGame));
        var gameplay = RuntimeHelpers.GetUninitializedObject(typeof(GuiScreenRunningGame));
        var center = (Vector3.Zero, Quaternion.Identity);
        GameInputBridge.MenuRay? Sample(object screen, float trigger) =>
            f.Input.UpdateMenuPointer(screen, center, center, (1600, 900), trigger);

        Sample(cancel, 0);
        Sample(cancel, 1);
        Assert.Null(Sample(passive, 1));
        var hover = f.Probe.Hover;
        Assert.Null(Sample(passive, 0));
        Assert.Null(Sample(passive, 1));
        Assert.Equal(hover, f.Probe.Hover);
        Assert.Equal(new[] { (true, 800, 450), (false, -1, -1) }, f.Probe.Buttons);
        Assert.NotNull(Sample(error, 1)?.Hit);
        Sample(error, 0);
        Sample(error, 1);
        Sample(error, 0);
        Assert.Equal(new[] { (true, 800, 450), (false, -1, -1), (true, 800, 450), (false, 800, 450) },
            f.Probe.Buttons);
        Sample(error, 1);
        hover = f.Probe.Hover;
        Assert.Null(Sample(gameplay, 1));
        Assert.Equal((false, -1, -1), f.Probe.Buttons[^1]);
        Assert.Null(Sample(gameplay, 0));
        Assert.Null(Sample(gameplay, 1));
        Assert.Equal(6, f.Probe.Buttons.Count);
        Assert.Equal(hover, f.Probe.Hover);
    }

    [Fact]
    public void FreshLeftSqueezeReclaimsCursorAndReleasesAtTheDraggedPosition()
    {
        var f = new Fixture();
        var screen = new object();
        var center = (Vector3.Zero, Quaternion.Identity);
        var right = (new Vector3(.25f, 0, 0), Quaternion.Identity);
        f.Input.UpdateMenuPointer(screen, center, center, (1600, 900), leftTrigger: 0);
        f.Input.InjectPhysicalMouseMotion(22, 25, 4, 0);
        f.Input.UpdateMenuPointer(screen, center, center, (1600, 900), leftTrigger: 1);
        f.Input.UpdateMenuPointer(screen, right, center, (1600, 900), leftTrigger: 1);
        Assert.Equal((960, 450), f.Probe.Hover);
        Assert.Equal(new[] { (true, 800, 450) }, f.Probe.Buttons);
        f.Input.UpdateMenuPointer(screen, right, center, (1600, 900), leftTrigger: 0);
        Assert.Equal(new[] { (true, 800, 450), (false, 960, 450) }, f.Probe.Buttons);
    }

    [Fact]
    public void OffPanelSqueezeCannotStartADragAndOffPanelReleaseEndsOne()
    {
        var f = new Fixture();
        object screen = new();
        var center = (Vector3.Zero, Quaternion.Identity);
        var miss = (new Vector3(0, 3, 0), Quaternion.Identity);
        void Sample((Vector3, Quaternion) aim, float trigger) =>
            f.Input.UpdateMenuPointer(screen, aim, center, (1600, 900), trigger);

        Sample(miss, 0);
        Sample(miss, 1);
        Sample(center, 1);
        Sample(center, 0);
        Assert.Empty(f.Probe.Buttons);
        Sample(center, 1);
        Sample(miss, 1);
        Assert.Single(f.Probe.Buttons);
        Sample(miss, 0);
        Assert.Equal(new[] { (true, 800, 450), (false, -1, -1) }, f.Probe.Buttons);
        Sample(center, 0);
        Assert.Equal(2, f.Probe.Buttons.Count);
    }

    [Theory]
    [InlineData("aim")]
    [InlineData("trigger")]
    [InlineData("screen")]
    [InlineData("panel")]
    [InlineData("mouse")]
    [InlineData("gamepad")]
    public void InterruptedTriggerCannotClickUntilReleasedAndSqueezedAgain(string interruption)
    {
        var f = new Fixture();
        object screen = new();
        var center = (Vector3.Zero, Quaternion.Identity);
        void Sample(float trigger) => f.Input.UpdateMenuPointer(screen, center, center, (1600, 900), trigger);
        Sample(0);
        Sample(1);
        switch (interruption)
        {
            case "aim": f.Input.UpdateMenuPointer(screen, null, center, (1600, 900), 1); break;
            case "trigger": f.Input.UpdateMenuPointer(screen, center, center, (1600, 900)); break;
            case "screen": screen = new(); Sample(1); break;
            case "panel": f.Input.EndMenuPointer(); break;
            case "mouse": f.Input.InjectPhysicalMouseMotion(22, 25, 4, 0); break;
            case "gamepad": f.Input.InjectControllerMouseMotion(22, 25, 4, 0); break;
        }
        Sample(1);
        if (interruption is "mouse" or "gamepad") Assert.Equal((22, 25), f.Probe.Hover);
        Sample(0);
        Assert.Equal(new[] { (true, 800, 450), (false, -1, -1) }, f.Probe.Buttons);
        Sample(1);
        Sample(0);
        Assert.Equal(new[] { (true, 800, 450), (false, -1, -1), (true, 800, 450), (false, 800, 450) },
            f.Probe.Buttons);
    }

    [Theory]
    [InlineData(1600, 900)]
    [InlineData(800, 1000)]
    public void MenuAimHoversDrawableCenterAndClearsOnMiss(int width, int height)
    {
        var f = new Fixture();
        var screen = new object();
        var aim = (Position: new Vector3(0, 0, -.5f), Orientation: Quaternion.Identity);
        Assert.NotNull(f.Input.UpdateMenuPointer(screen, aim, (Vector3.Zero, Quaternion.Identity), (width, height)));
        Assert.Equal((width / 2, height / 2), f.Probe.Hover);
        Assert.Null(f.Input.UpdateMenuPointer(screen, (new Vector3(0, 3, -.5f), aim.Orientation),
            (Vector3.Zero, Quaternion.Identity), (width, height))?.Hit);
        Assert.Equal((-1, -1), f.Probe.Hover);
        Assert.Empty(f.Probe.Events);
    }

    [Theory]
    [InlineData(false, 1600, 900, 1520, 90)]
    [InlineData(true, 800, 1000, 760, 100)]
    public void DeliberateTraditionalInputKeepsCursorUntilReaimNearPanelEdge(
        bool gamepad, int width, int height, int edgeX, int edgeY)
    {
        var f = new Fixture();
        object screen = new();
        var anchor = (new Vector3(4, 1, 2), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));
        var extent = (width, height);
        var center = (anchor.Item1, anchor.Item2);
        Assert.NotNull(f.Input.UpdateMenuPointer(screen, center, anchor, extent)?.Hit);
        if (gamepad) f.Input.InjectControllerMouseMotion(22, 25, 4, 0);
        else f.Input.InjectPhysicalMouseMotion(22, 25, 4, 0);
        Assert.Null(f.Input.UpdateMenuPointer(screen, (center.Item1 + new Vector3(0, .002f, 0), center.Item2),
            anchor, extent));
        Assert.Equal((22, 25), f.Probe.Hover);
        // Parallel ray, at 0.5625 radians to the right and 40% of the height above center.
        var edge = (new Vector3(4, 1 + (width > height ? .56251f : 1.25001f), .93338f),
            anchor.Item2);
        Assert.NotNull(f.Input.UpdateMenuPointer(screen, edge, anchor, extent)?.Hit);
        Assert.InRange(f.Probe.Hover!.Value.X, edgeX - 1, edgeX + 1);
        Assert.InRange(f.Probe.Hover!.Value.Y, edgeY - 1, edgeY + 1);
        Assert.Null(f.Input.UpdateMenuPointer(screen, null, anchor, extent));
        Assert.Equal((-1, -1), f.Probe.Hover);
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
