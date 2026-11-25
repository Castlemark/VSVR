using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal readonly record struct MenuRay(Vector3 Origin, Vector3 Direction, Vector3? Hit, Vector2? PanelUv);
    internal readonly record struct MenuTarget(object Owner, GuiComposer? Primary, GuiComposer? Secondary = null,
        Action<MouseEvent>? PrimaryPress = null, MenuGuiPointer.WorldTarget? World = null);

    private MenuTarget? menuTarget;
    private object? menuPointerScreen => menuTarget?.Owner;
    private GuiComposer? pressedComposer;
    private MenuGuiPointer.WorldTarget? pressedWorld;
    private bool PointerPressed => pressedComposer != null || pressedWorld != null;
    private (int X, int Y)? pointerHover;
    private bool traditionalCursor, triggerArmed, menuXrFocused;
    private Vector3? lastPanelHit, takeoverHit;
    private object? resumeMenuPointerScreen;

    internal static bool AllowsMenuPointer(object screen) =>
        screen is not (GuiScreenLoadingGame or GuiScreenRunningGame);

    internal void ObserveMenuXrFocus(bool focused)
    {
        if (menuXrFocused && !focused && menuTarget is { } target)
        {
            if (!traditionalCursor) resumeMenuPointerScreen = target.Owner;
            CancelMenuPress();
        }
        menuXrFocused = focused;
    }

    internal MenuRay? UpdateMenuPointer(MenuTarget target, (Vector3 Position, Quaternion Orientation)? aim,
        VrMenuPanelGeometry panel, float? leftTrigger)
    {
        if (menuTarget != target)
        {
            CancelMenuPress();
            MoveMenuHover(null);
            menuTarget = target;
        }
        if (aim is not { } pose)
        {
            CancelMenuPress();
            MoveMenuHover(null);
            lastPanelHit = takeoverHit = null;
            return null;
        }

        bool squeeze = false, release = false;
        if (leftTrigger is not { } value) CancelMenuPress();
        else if (value <= .4f)
        {
            triggerArmed = true;
            release = PointerPressed;
        }
        else if (value >= .6f && triggerArmed)
        {
            triggerArmed = false;
            squeeze = true;
        }

        Vector3 origin = panel.ToLocal(pose.Position), direction = panel.AimDirection(pose.Orientation);
        var hit = panel.Hit(origin, direction);
        if (hit is { Uv: var canvasUv } && target.World is { } world)
        {
            var (x, y) = MenuGuiPointer.RasterPoint(canvasUv, panel.Extent);
            if (!world.Workspace.HitSections(x, y)) hit = null;
        }
        lastPanelHit = hit?.Position;
        if (physicalMouseButtons?.Count > 0 || controllerMouseButtons?.Count > 0 || touchMouseButtons?.Count > 0)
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
            if (!squeeze && Vector3.DistanceSquared(next.Position, takeoverHit.Value) < .065f * .065f) return null;
            traditionalCursor = false;
            takeoverHit = null;
        }

        if (hit is { Uv: var uv })
        {
            var (x, y) = MenuGuiPointer.RasterPoint(uv, panel.Extent);
            MoveMenuHover((x, y));
            if (menuTarget == target && squeeze)
            {
                if (target.World is { } worldTarget)
                {
                    pressedWorld = worldTarget;
                    worldTarget.Button(x, y, down: true);
                }
                else
                {
                    Press(target.Primary, x, y, target.PrimaryPress);
                    if (menuTarget == target && pressedComposer == null) Press(target.Secondary, x, y);
                }
            }
            else if (release) Release(x, y, cancel: false);
        }
        else
        {
            MoveMenuHover(null);
            if (release) Release(-1, -1, cancel: false);
        }
        return new(origin, direction, hit?.Position, hit?.Uv);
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
        MoveMenuHover(null);
        traditionalCursor = true;
        takeoverHit = lastPanelHit ?? takeoverHit;
    }

    internal void NoteGamepadCursorWarp(float x, float y)
    {
        if (!traditionalCursor) TakeTraditionalCursor((x, y));
    }

    private void MoveMenuHover((int X, int Y)? point)
    {
        if (point == pointerHover || menuTarget is not { } target) return;
        var previous = pointerHover;
        pointerHover = point;
        int x = point?.X ?? (PointerPressed ? previous?.X ?? -1 : -1);
        int y = point?.Y ?? -1;
        int dx = point.HasValue && previous.HasValue ? x - previous.Value.X : 0;
        int dy = point.HasValue && previous.HasValue ? y - previous.Value.Y : 0;
        if (target.World is { } world) world.Move(x, y, dx, dy);
        if (target.Primary is { } primary) MenuGuiPointer.Move(primary, x, y, dx, dy);
        if (menuTarget == target && target.Secondary is { } secondary) MenuGuiPointer.Move(secondary, x, y, dx, dy);
    }

    private void Press(GuiComposer? composer, int x, int y, Action<MouseEvent>? press = null)
    {
        if (composer == null) return;
        pressedComposer = composer;
        if (!MenuGuiPointer.Button(composer, x, y, down: true, press: press) && ReferenceEquals(composer, pressedComposer))
            Release(-1, -1, cancel: true);
    }

    private void CancelMenuPress()
    {
        triggerArmed = false;
        Release(-1, -1, cancel: true);
    }

    private void Release(int x, int y, bool cancel)
    {
        var composer = pressedComposer;
        var world = pressedWorld;
        pressedComposer = null;
        pressedWorld = null;
        world?.Button(x, y, down: false, cancel);
        if (composer != null) MenuGuiPointer.Button(composer, x, y, down: false, cancel);
    }
}
