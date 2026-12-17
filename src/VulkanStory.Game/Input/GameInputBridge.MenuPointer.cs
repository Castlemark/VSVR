using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal readonly record struct MenuRay(Vector3 Origin, Vector3 Direction, Vector3? Hit, Vector2? PanelUv,
        GuiDialog? Dialog = null, Vector3? FlatHit = null, GuiElement? Widget = null);
    internal readonly record struct RaisedMenuHit(Vector3 Position, Vector2 Uv, GuiDialog? Dialog, Vector3 Normal,
        GuiElementSlider? Slider = null, GuiElement? Widget = null, bool BlocksFlat = false);
    internal delegate RaisedMenuHit? RaisedMenuProbe(Vector3 origin, Vector3 direction, Vector2? flatUv, GuiDialog? dialog);
    internal readonly record struct MenuTarget(object Owner, GuiComposer? Primary, GuiComposer? Secondary = null,
        Action<MouseEvent>? PrimaryPress = null, MenuGuiPointer.WorldTarget? World = null, bool MenuCellDepth = false);

    private MenuTarget? menuTarget;
    private object? menuPointerScreen => menuTarget?.Owner;
    private GuiComposer? pressedComposer;
    private GuiElement? pressedMenuControl;
    internal GuiElement? PressedMenuControl => pressedComposer is { } owner && pressedMenuControl is { } control &&
        VrControlCapture.Contains(owner, control) ? control : null;
    internal object? MenuPressToken { get; private set; }
    internal (GuiElementMainMenuCell Cell, bool Edit)? PressedMenuCell { get; private set; }
    private MenuGuiPointer.WorldGesture? pressedWorld;
    internal GuiElement? HeldWorldControl(GuiDialog dialog) => pressedWorld?.HeldControl(dialog);
    internal object? WorldPressToken => pressedWorld;
    internal int? MenuDragY => flatDragPoint?.Y;
    internal bool WorldPointerPressed => pressedWorld != null;
    // The stock main-menu input API does not implement its MouseButton getter.
    internal bool MenuGestureActive => PointerPressed || OtherMouseGestureActive;
    private bool OtherMouseGestureActive =>
        physicalMouseButtons?.Count > 0 || controllerMouseButtons?.Count > 0 || touchMouseButtons?.Count > 0;
    internal MenuGuiPointer.WorldGesture? HeldWorldSlider =>
        pressedWorld is { Cancelled: false, Slider: not null } ? pressedWorld : null;
    internal int? WorldDragX => flatDragPoint?.X;
    internal float SliderOverpull { get; private set; }
    private bool PointerPressed => pressedComposer != null || pressedWorld != null;
    private (int X, int Y)? pointerHover;
    private (int X, int Y)? flatDragPoint;
    private (int X, int Y)? dragOffset;
    private GuiElementSlider? raisedDragSlider;
    private (Vector3 Origin, Vector3 Direction)? sliderDragRay;
    private int sliderDragX;
    private GuiDialog? pointerHoverDialog;
    private bool traditionalCursor;
    private TrackedAction<float> reservedClick, simulatedSecondary, scrollInput;
    private XrRuntime.XrGripPose? pointerAim;
    internal readonly record struct PointerInput(XrRuntime.XrGripPose? Aim, float? Trigger,
        TrackedAction<float> Primary, TrackedAction<float> Secondary, TrackedAction<Vector2> Scroll,
        TrackedAction<float> Middle);
    private enum PointerSource { Reserved, Mapped, Secondary, Middle }
    private PointerSource pressSource;
    private bool? menuXrFocused;
    private int scrollDirection;
    private float scrollRepeat;
    private Vector3? lastPanelHit, takeoverHit;
    private object? resumeMenuPointerScreen;

    private void ObserveTracking(XrRuntime.TrackingFrame frame, bool canPoint, float? elapsed)
    {
        var previous = Frame.Tracking;
        ObserveMenuXrFocus(frame.Focused);
        var aim = canPoint && frame.Focused && frame.PrimaryHand.Profile != null ? frame.PrimaryHand.Aim.FullyTracked : null;
        if (aim == null ||
            frame.RightPrimaryHand != previous.RightPrimaryHand || frame.PrimaryHand.Profile != previous.PrimaryHand.Profile ||
            frame.SessionGeneration != previous.SessionGeneration ||
            frame.LocalSpace != previous.LocalSpace || frame.InputRevision != previous.InputRevision)
        {
            pointerAim = aim;
            CancelMenuPress();
            MoveMenuHover(null);
            lastPanelHit = takeoverHit = null;
            return;
        }
        pointerAim = pointerAim is { } last && elapsed is > 0 and < .1f
            ? SmoothAim(last, aim.Value, elapsed.Value) : aim;
        if (frame.PrimaryHand.TriggerOrSelect.HasValue != previous.PrimaryHand.TriggerOrSelect.HasValue)
        {
            reservedClick = default;
            if (PointerPressed && pressSource == PointerSource.Reserved) Release(-1, -1, cancel: true);
        }
    }

    private static XrRuntime.XrGripPose SmoothAim(XrRuntime.XrGripPose previous, XrRuntime.XrGripPose aim, float seconds)
    {
        // Only the Menu Pointer follows the filtered pose. Buttons and gameplay aim stay instantaneous.
        var from = Vector3.Transform(-Vector3.UnitZ, previous.Orientation);
        var to = Vector3.Transform(-Vector3.UnitZ, aim.Orientation);
        float motion = MathF.Max(Vector3.Distance(from, to), Vector3.Distance(previous.Position, aim.Position));
        float excess = MathF.Max(0, motion / XrRuntime.MenuMarkerAngularRadiusTangent - 1);
        float weight = 1 - MathF.Exp(-seconds * (1 / .050f + excess / .020f));
        return new(Vector3.Lerp(previous.Position, aim.Position, weight),
            Quaternion.Normalize(Quaternion.Slerp(previous.Orientation, aim.Orientation, weight)));
    }

    internal static bool AllowsMenuPointer(object screen) =>
        screen is not (GuiScreenLoadingGame or GuiScreenRunningGame);

    internal void ObserveMenuXrFocus(bool focused)
    {
        if (menuXrFocused != false && !focused && menuTarget is { } target)
        {
            if (!traditionalCursor) resumeMenuPointerScreen = target.Owner;
            CancelMenuPress();
        }
        menuXrFocused = focused;
    }

    internal MenuRay? UpdateMenuPointer(MenuTarget target, (Vector3 Position, Quaternion Orientation)? aim,
        VrMenuPanelGeometry panel, float? leftTrigger, bool? bumper = null, float? scroll = null, float delta = 0,
        RaisedMenuProbe? probe = null, System.Func<GuiElementSlider, Vector3, Vector3, float?>? sliderProbe = null,
        PointerInput? mapped = null)
    {
        flatDragPoint = null;
        if (menuTarget != target)
        {
            CancelMenuPress();
            MoveMenuHover(null);
            menuTarget = target;
        }
        // A newly opened dialog can block the old targets before its logical layout
        // has been captured. Wait for that layout rather than clicking through it.
        if (target.World is { } pending)
        {
            if (pending.Workspace.RemoveIneligibleDialogs())
            {
                CancelMenuPress();
                MoveMenuHover(null);
            }
            if (pending.Workspace.Geometry == null || pending.HasUncapturedDialog())
            {
                EndMenuPointer();
                return null;
            }
        }
        if (aim is not { } pose || menuXrFocused == false)
        {
            CancelMenuPress();
            MoveMenuHover(null);
            lastPanelHit = takeoverHit = null;
            return null;
        }

        reservedClick = Button(reservedClick, leftTrigger);
        if (mapped == null) simulatedSecondary = Button(simulatedSecondary, bumper == null ? null : bumper.Value ? 1f : 0f);
        var primary = mapped?.Primary ?? default;
        var secondary = mapped?.Secondary ?? simulatedSecondary;
        bool reservedPress = reservedClick.Phase == ActionPhase.Pressed;
        var middle = mapped?.Middle ?? default;
        PointerSource? source = reservedPress ? PointerSource.Reserved :
            primary.Phase == ActionPhase.Pressed ? PointerSource.Mapped :
            secondary.Phase == ActionPhase.Pressed ? PointerSource.Secondary :
            middle.Phase == ActionPhase.Pressed ? PointerSource.Middle : null;
        bool release = false;
        if (reservedPress && PointerPressed && pressSource is PointerSource.Secondary or PointerSource.Middle)
        {
            Release(-1, -1, cancel: true);
            if (menuTarget != target) return null;
        }
        // Only the source that started a drag can finish it. A missing source
        // cancels stock capture rather than delivering a drop at the current hit.
        if (PointerPressed)
        {
            var held = pressSource switch
            {
                PointerSource.Mapped => primary,
                PointerSource.Secondary => secondary,
                PointerSource.Middle => middle,
                _ => reservedClick
            };
            if (held.Phase == ActionPhase.Released) release = true;
            else if (!held.Active) Release(-1, -1, cancel: true);
            if (!release) source = null;
        }

        Vector3 origin = panel.ToLocal(pose.Position), direction = panel.AimDirection(pose.Orientation);
        var hit = target.World == null ? panel.Hit(origin, direction) : null;
        (int X, int Y)? worldPoint = null;
        GuiDialog? hitDialog = null;
        if (target.World is { } world && world.Workspace.Hit(origin, direction, world.ModalDialog) is { } worldHit)
        {
            hitDialog = worldHit.Dialog;
            hit = (worldHit.Position, worldHit.Uv);
            worldPoint = MenuGuiPointer.RasterPoint(worldHit.Uv, panel.Extent);
        }
        var flatHit = hit?.Position;
        flatDragPoint = hit is { } flat ? MenuGuiPointer.RasterPoint(flat.Uv, panel.Extent) : null;
        GuiElementSlider? pressedRaisedSlider = null;
        GuiElement? raisedWidget = null;
        if (!traditionalCursor && probe?.Invoke(origin, direction, hit?.Uv, hitDialog) is { } raised)
        {
            if (raised.BlocksFlat)
            {
                hit = null;
                hitDialog = null;
                worldPoint = null;
            }
            else
            {
                hit = (raised.Position, raised.Uv);
                hitDialog = raised.Dialog;
                worldPoint = MenuGuiPointer.RasterPoint(raised.Uv, panel.Extent);
                raisedWidget = raised.Widget;
                if (source.HasValue) pressedRaisedSlider = raised.Slider;
            }
        }
        (int X, int Y) StableDragPoint((int X, int Y) point) =>
            dragOffset is { } offset ? (point.X + offset.X, point.Y + offset.Y) : point;

        void StartDrag(GuiElement? widget, int x, int y)
        {
            if (widget is GuiElementSlider slider)
            {
                raisedDragSlider = slider;
                sliderDragRay = (origin, direction);
                sliderDragX = x;
            }
            else if (widget is GuiElementScrollbar && flatDragPoint is { } start)
                dragOffset = (x - start.X, y - start.Y);
        }

        (int X, int Y)? SliderDragPoint()
        {
            if (raisedDragSlider is not { } slider) return null;
            // Only pointer motion, not changes to the animated surface, moves the stock thumb.
            if (sliderProbe == null) return null;
            if (sliderDragRay != (origin, direction))
            {
                if (sliderProbe.Invoke(slider, origin, direction) is not { } projectedX) return null;
                var (min, max, centerOffset) = VrSliderMotion.Rail(slider);
                if (max <= min) return null;
                sliderDragRay = (origin, direction);
                float x = projectedX - centerOffset;
                sliderDragX = (int)MathF.Round(x);
                SliderOverpull = (x - Math.Clamp(x, min, max)) / (max - min);
            }
            return (sliderDragX, (int)(slider.Bounds.renderY + slider.Bounds.InnerHeight * .5));
        }

        int PressX(int x)
        {
            if (pressedRaisedSlider is not { } slider) return x;
            var (min, max, centerOffset) = VrSliderMotion.Rail(slider);
            return max > min ? Math.Max((int)Math.Ceiling(slider.Bounds.renderX), (int)MathF.Round(x - centerOffset)) : x;
        }
        lastPanelHit = flatHit;
        int scrollStep = SampleScroll(scroll, hit.HasValue, delta);
        if (OtherMouseGestureActive)
        {
            CancelMenuPress();
            takeoverHit = lastPanelHit ?? takeoverHit;
            return null;
        }
        if (resumeMenuPointerScreen != null)
        {
            if (ReferenceEquals(target.Owner, resumeMenuPointerScreen))
            {
                traditionalCursor = false;
                takeoverHit = null;
            }
            resumeMenuPointerScreen = null;
        }
        if (traditionalCursor)
        {
            if (hit is not { } next) return null;
            takeoverHit ??= next.Position;
            if (!source.HasValue && scrollStep == 0 &&
                Vector3.DistanceSquared(next.Position, takeoverHit.Value) < .065f * .065f) return null;
            traditionalCursor = false;
            takeoverHit = null;
        }

        if (target.World is { } worldTarget)
        {
            if (worldPoint is { } point && !PointerPressed) worldPoint = (PressX(point.X), point.Y);
            // Stock drags can derive movement from absolute coordinates. Keep
            // their last position on a canvas miss; only button events use the
            // outside point, so a deliberate outside press still reaches stock.
            bool crossesPanels = PointerPressed && !ReferenceEquals(hitDialog, pressedWorld?.Dialog);
            if (SliderDragPoint() is { } sliderPoint && pressedWorld?.Dialog is { } sliderDialog)
                MoveMenuHover(sliderPoint, sliderDialog);
            else if (!PointerPressed || (worldPoint.HasValue && !crossesPanels))
                MoveMenuHover(dragOffset != null && flatDragPoint is { } drag ? StableDragPoint(drag) : worldPoint, hitDialog);
            else if (!release && hitDialog == null && pressedWorld?.Dialog is { } dragging &&
                worldTarget.Workspace.HitPanel(dragging, origin, direction) is { } dragHit)
                MoveMenuHover(StableDragPoint(MenuGuiPointer.RasterPoint(dragHit.Uv, panel.Extent)), dragging);
            var (x, y) = worldPoint ?? (-1, -1);
            if (release && menuTarget == target)
            {
                Release(x, y, cancel: worldTarget.HasUncapturedDialog(), hitDialog);
                // Clear the old hover only after its release has stopped stock drags.
                if (crossesPanels && menuTarget == target) MoveMenuHover(worldPoint, hitDialog);
            }
            // Some stock controls (e.g. Map drag) end their gesture on any
            // mouse-up. Keep one active button; a second edge cannot end it.
            if (menuTarget == target && !PointerPressed && source.HasValue && !worldTarget.HasUncapturedDialog())
            {
                pressSource = source.Value;
                var gesture = new MenuGuiPointer.WorldGesture(worldTarget, PressButton, hitDialog, this);
                pressedWorld = gesture;
                gesture.Press(x, y);
                if (hitDialog != null && ReferenceEquals(pressedWorld, gesture)) StartDrag(gesture.HeldControl(hitDialog), x, y);
            }
            if (menuTarget == target && scrollStep != 0 && !worldTarget.HasUncapturedDialog())
                worldTarget.Scroll(hitDialog!, x, y, scrollStep);
        }
        else if (hit is { Uv: var uv })
        {
            var (x, y) = MenuGuiPointer.RasterPoint(uv, panel.Extent);
            if (!PointerPressed) x = PressX(x);
            MoveMenuHover(SliderDragPoint() ?? (dragOffset != null && flatDragPoint is { } drag ? StableDragPoint(drag) : (x, y)));
            if (release) Release(x, y, cancel: false);
            if (menuTarget == target && !PointerPressed && source.HasValue)
            {
                pressSource = source.Value;
                Press(target.Primary, x, y, target.PrimaryPress);
                if (menuTarget == target && pressedComposer == null) Press(target.Secondary, x, y);
                StartDrag(PressedMenuControl, x, y);
            }
            if (menuTarget == target && scrollStep != 0)
                MenuGuiPointer.Scroll(target.Primary, target.Secondary, x, y, scrollStep);
        }
        else
        {
            MoveMenuHover(SliderDragPoint());
            if (release) Release(-1, -1, cancel: false);
        }
        return new(origin, direction, hit?.Position, hit?.Uv, hitDialog, flatHit, raisedWidget);
    }

    internal void EndMenuPointer(bool enteringGameplay = false)
    {
        if (enteringGameplay) resumeMenuPointerScreen = null;
        CancelMenuPress();
        MoveMenuHover(null);
        menuTarget = null;
        traditionalCursor = false;
        lastPanelHit = takeoverHit = null;
    }

    private void TakeTraditionalCursor((float X, float Y)? position = null)
    {
        if (menuTarget == null) return;
        if (PointerPressed) CancelMenuPress();
        scrollInput = default;
        scrollDirection = 0;
        MoveMenuHover(null);
        traditionalCursor = true;
        takeoverHit = lastPanelHit ?? takeoverHit;
    }

    internal void NoteGamepadCursorWarp(float x, float y)
    {
        if (!traditionalCursor) TakeTraditionalCursor((x, y));
    }

    private void MoveMenuHover((int X, int Y)? point, GuiDialog? dialog = null)
    {
        if ((point == pointerHover && ReferenceEquals(dialog, pointerHoverDialog)) || menuTarget is not { } target) return;
        var previous = pointerHover;
        var previousDialog = pointerHoverDialog;
        pointerHover = point;
        pointerHoverDialog = dialog;
        int x = point?.X ?? -1;
        int y = point?.Y ?? -1;
        int dx = point.HasValue && previous.HasValue ? x - previous.Value.X : 0;
        int dy = point.HasValue && previous.HasValue ? y - previous.Value.Y : 0;
        if (target.World is { } world)
        {
            if (!ReferenceEquals(previousDialog, dialog))
            {
                if (previousDialog != null) world.Move(previousDialog, -1, -1, 0, 0);
                dx = dy = 0;
            }
            if (dialog != null) world.Move(dialog, x, y, dx, dy, pressedWorld);
        }
        if (target.Primary is { } primary) MenuGuiPointer.Move(primary, x, y, dx, dy);
        if (menuTarget == target && target.Secondary is { } secondary) MenuGuiPointer.Move(secondary, x, y, dx, dy);
    }

    private void Press(GuiComposer? composer, int x, int y, Action<MouseEvent>? press = null)
    {
        if (composer == null) return;
        pressedComposer = composer;
        bool handled = MenuGuiPointer.Button(composer, x, y, true, out var button, press: press, button: PressButton);
        if (!ReferenceEquals(composer, pressedComposer)) return;
        if (!handled) Release(-1, -1, cancel: true);
        else
        {
            pressedMenuControl = button;
            MenuPressToken = button == null ? null : new object();
            if (menuTarget is { MenuCellDepth: true } &&
                button is GuiElementMainMenuCell cell && VrMenuCellCapture.At(composer, (x, y)) is { } part &&
                ReferenceEquals(part.Cell, cell))
                PressedMenuCell = (cell, part.Edit);
        }
    }

    private EnumMouseButton PressButton => pressSource switch
    {
        PointerSource.Secondary => EnumMouseButton.Right,
        PointerSource.Middle => EnumMouseButton.Middle,
        _ => EnumMouseButton.Left
    };

    internal void WithPointerModifiers(ClientMain client, Action dispatch)
    {
        if (Frame.Owner.Context != InputContext.Menu || !ReferenceEquals(Frame.Owner.Owner, client))
        {
            dispatch();
            return;
        }
        bool shift = Actions[VrCommands.ShiftClick].Active, ctrl = Actions[VrCommands.CtrlClick].Active;
        if (!shift && !ctrl) { dispatch(); return; }

        // Stock grids read the keyboard directly. Never hold movement keys between callbacks.
        var keys = client.api.Input.KeyboardKeyState;
        bool physicalShift = keys[(int)GlKeys.LShift], physicalCtrl = keys[(int)GlKeys.LControl];
        try
        {
            keys[(int)GlKeys.LShift] |= shift;
            keys[(int)GlKeys.LControl] |= ctrl;
            dispatch();
        }
        finally
        {
            keys[(int)GlKeys.LShift] = physicalShift;
            keys[(int)GlKeys.LControl] = physicalCtrl;
        }
    }

    private void CancelMenuPress()
    {
        reservedClick = simulatedSecondary = scrollInput = default;
        scrollDirection = 0;
        Release(-1, -1, cancel: true);
    }

    private int SampleScroll(float? axis, bool hit, float delta)
    {
        if (!float.IsFinite(axis.GetValueOrDefault())) axis = null;
        float magnitude = Math.Abs(axis.GetValueOrDefault());
        scrollInput = scrollInput.Next(axis, false, magnitude >= .5f, magnitude <= .25f);
        int direction = scrollInput.Active && hit && magnitude >= .5f ? Math.Sign(axis.GetValueOrDefault()) : 0;
        if (direction == 0) return scrollDirection = 0;
        scrollRepeat -= float.IsFinite(delta) ? Math.Clamp(delta, 0, .1f) : 0;
        if (direction == scrollDirection && scrollRepeat > 0) return 0;
        scrollRepeat = direction == scrollDirection ? .12f : .25f;
        return scrollDirection = direction;
    }

    private void Release(int x, int y, bool cancel, GuiDialog? releaseDialog = null)
    {
        var composer = pressedComposer;
        var world = pressedWorld;
        if (composer != null && PressedMenuCell is { } held &&
            (VrMenuCellCapture.At(composer, (x, y)) is not { } part || (part.Cell, part.Edit) != held))
        {
            // Press motion can uncover an adjacent action under the same ray.
            (x, y) = (-1, -1);
            cancel = true;
        }
        pressedComposer = null;
        pressedMenuControl = null;
        MenuPressToken = null;
        PressedMenuCell = null;
        pressedWorld = null;
        dragOffset = null;
        raisedDragSlider = null;
        sliderDragRay = null;
        SliderOverpull = 0;
        world?.Release(x, y, cancel, releaseDialog);
        if (composer != null) MenuGuiPointer.Button(composer, x, y, down: false, out _, cancel, button: PressButton);
    }
}
