using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal readonly record struct MenuRay(Vector3 Origin, Vector3 Direction, Vector3? Hit, Vector2? PanelUv);
    private object? menuPointerScreen;
    private (int X, int Y)? pointerHover;
    private bool traditionalCursor, pointerMovedCursor;
    private bool triggerArmed, pointerPressed;
    private Vector3? lastPanelHit, takeoverHit;
    private bool menuXrFocused;
    private object? resumeMenuPointerScreen;
    private static readonly AccessTools.FieldRef<ScreenManager, GuiComposer> MainMenuComposer =
        AccessTools.FieldRefAccess<ScreenManager, GuiComposer>("mainMenuComposer");
    private static readonly AccessTools.FieldRef<ScreenManager, GuiScreen> CurrentScreen =
        AccessTools.FieldRefAccess<ScreenManager, GuiScreen>("CurrentScreen");

    internal static bool AllowsMenuPointer(object screen) =>
        screen is not (GuiScreenLoadingGame or GuiScreenRunningGame);

    internal void ObserveMenuXrFocus(bool focused)
    {
        // Snapshot ownership before polling desktop events from the dashboard.
        if (menuXrFocused && !focused && menuPointerScreen != null)
        {
            if (!traditionalCursor) resumeMenuPointerScreen = menuPointerScreen;
            CancelMenuPress();
        }
        menuXrFocused = focused;
    }

    internal MenuRay? UpdateMenuPointer(object screen, (Vector3 Position, Quaternion Orientation)? aim,
        (Vector3 Position, Quaternion Heading) anchor, (int Width, int Height) drawable, float? leftTrigger = null)
    {
        if (!AllowsMenuPointer(screen))
        {
            EndMenuPointer(restoreCursor: true, enteringGameplay: screen is GuiScreenRunningGame);
            return null;
        }
        if (!ReferenceEquals(screen, menuPointerScreen))
        {
            CancelMenuPress();
            MoveMenuHover(null, force: pointerHover.HasValue);
            menuPointerScreen = screen;
        }
        if (aim is not { } pose)
        {
            CancelMenuPress();
            MoveMenuHover(null);
            lastPanelHit = takeoverHit = null;
            return null;
        }

        // Require a tracked, released sample after any interruption. Hysteresis
        // prevents analog trigger jitter from generating additional clicks.
        bool squeeze = false, release = false;
        if (leftTrigger is not { } value) CancelMenuPress();
        else if (value <= .4f)
        {
            release = pointerPressed;
            triggerArmed = true;
        }
        else if (value >= .6f && triggerArmed)
        {
            triggerArmed = false;
            squeeze = true;
        }

        var inverse = Quaternion.Inverse(anchor.Heading);
        var origin = Vector3.Transform(pose.Position - anchor.Position, inverse);
        var direction = Vector3.Transform(-Vector3.UnitZ, Quaternion.Concatenate(pose.Orientation, inverse));
        var hit = HitMenuCylinder(origin, direction, drawable.Width / (float)drawable.Height);
        lastPanelHit = hit;
        if (physicalMouseButtons?.Count > 0 || controllerMouseButtons?.Count > 0 ||
            touchMouseButtons?.Count > 0)
        {
            takeoverHit = hit ?? takeoverHit;
            return null;
        }
        if (resumeMenuPointerScreen != null)
        {
            if (ReferenceEquals(screen, resumeMenuPointerScreen))
            {
                traditionalCursor = false;
                takeoverHit = null;
            }
            resumeMenuPointerScreen = null;
        }
        if (traditionalCursor)
        {
            if (hit is not { } target) return null;
            takeoverHit ??= target;
            // Compare against the takeover aim, not the previous sample, so a slow
            // intentional motion can reclaim without ordinary tracking jitter doing so.
            if (!squeeze && Vector3.DistanceSquared(target, takeoverHit.Value) < .065f * .065f) return null;
            traditionalCursor = false;
            takeoverHit = null;
        }
        Vector2? panelUv = null;
        if (hit is { } point)
        {
            float u = .5f + MathF.Atan2(point.X, -point.Z) * XrRuntime.MenuPanelRadius / XrRuntime.MenuPanelArcWidth;
            float v = .5f - point.Y * drawable.Width / (XrRuntime.MenuPanelArcWidth * drawable.Height);
            panelUv = new(u, v);
            MoveMenuHover((Math.Clamp((int)(u * drawable.Width), 0, drawable.Width - 1),
                Math.Clamp((int)(v * drawable.Height), 0, drawable.Height - 1)));
            if (squeeze) DispatchMenuButton(down: true, pointerHover!.Value);
            else if (release) DispatchMenuButton(down: false, pointerHover!.Value);
        }
        else
        {
            if (release) DispatchMenuButton(down: false, (-1, -1));
            MoveMenuHover(null);
        }
        return new(origin, direction, hit, panelUv);
    }

    internal void EndMenuPointer(bool restoreCursor = false, bool enteringGameplay = false)
    {
        if (enteringGameplay) resumeMenuPointerScreen = null;
        if (menuPointerScreen == null) return;
        CancelMenuPress();
        if (pointerMovedCursor && restoreCursor)
        {
            var (x, y) = cursorPosition();
            if (enteringGameplay) bindings.SetMousePosition(x, y);
            else DispatchCursorMotion(x, y, 0, 0);
        }
        else if (!enteringGameplay) MoveMenuHover(null);
        menuPointerScreen = null;
        traditionalCursor = pointerMovedCursor = false;
        pointerHover = null;
        lastPanelHit = takeoverHit = null;
    }

    // Mouse buttons/wheel can take over without an accompanying motion event.
    private void TakeTraditionalCursor((float X, float Y)? position = null)
    {
        if (menuPointerScreen == null) return;
        if (pointerPressed) CancelMenuPress();
        traditionalCursor = true;
        takeoverHit = lastPanelHit ?? takeoverHit;
        pointerHover = null;
        if (pointerMovedCursor && position is { } p) DispatchCursorMotion(p.X, p.Y, 0, 0);
        pointerMovedCursor = false;
    }

    internal void NoteGamepadCursorWarp(float x, float y)
    {
        if (menuPointerScreen == null || traditionalCursor) return;
        TakeTraditionalCursor((x, y));
    }

    private static Vector3? HitMenuCylinder(Vector3 origin, Vector3 direction, float aspect)
    {
        const float radius = XrRuntime.MenuPanelRadius, width = XrRuntime.MenuPanelArcWidth;
        float a = direction.X * direction.X + direction.Z * direction.Z;
        if (a < 1e-6f) return null;
        float b = origin.X * direction.X + origin.Z * direction.Z;
        float c = origin.X * origin.X + origin.Z * origin.Z - radius * radius;
        float discriminant = b * b - a * c;
        if (discriminant <= 0) return null;
        // The panel faces inward: only the outward crossing of the cylinder is visible.
        float distance = (-b + MathF.Sqrt(discriminant)) / a;
        if (distance <= 0) return null;
        Vector3 point = origin + direction * distance;
        return MathF.Abs(MathF.Atan2(point.X, -point.Z)) <= width / (2 * radius) &&
            MathF.Abs(point.Y) <= width / (2 * aspect) ? point : null;
    }

    private void MoveMenuHover((int X, int Y)? point, bool force = false)
    {
        if (!force && point == pointerHover &&
            (point == null || (bindings.MouseX, bindings.MouseY) == (point.Value.X, point.Value.Y))) return;
        var previous = pointerHover;
        pointerHover = point;
        pointerMovedCursor = true;
        var (x, y) = point ?? (-1, -1);
        // Clear hover off the panel but keep the last horizontal drag position
        // (stock sliders read the shared X, even outside their bounds).
        if (point == null && pointerPressed) x = (int)bindings.MouseX;
        DispatchCursorMotion(x, y, point.HasValue && previous.HasValue ? x - previous.Value.X : 0,
            point.HasValue && previous.HasValue ? y - previous.Value.Y : 0);
    }

    private void CancelMenuPress()
    {
        triggerArmed = false;
        if (pointerPressed) DispatchMenuButton(down: false, (-1, -1));
    }

    private void DispatchMenuButton(bool down, (int X, int Y) point)
    {
        pointerPressed = down;
        bindings.SetMousePosition(point.X, point.Y);
        foreach (MouseEventHandler handler in platform.mouseEventHandlers)
        {
            var e = new MouseEvent(point.X, point.Y, EnumMouseButton.Left, 0);
            if (down) handler.OnMouseDown(e);
            else if (handler is ScreenManager manager && menuPointerScreen is GuiScreen origin &&
                (!ReferenceEquals(origin, CurrentScreen(manager)) || !origin.IsOpened))
            {
                // ScreenManager normally forwards to the *current* screen.
                // Release the original cached controls without touching the new screen.
                ScreenManager.MouseButtonState[(int)EnumMouseButton.Left] = false;
                if (origin.ElementComposer?.Composed == true) origin.OnMouseUp(e);
                else if (origin.ShowMainMenu) MainMenuComposer(origin.ScreenManager)?.OnMouseUp(e);
            }
            else handler.OnMouseUp(e);
        }
    }

    private void DispatchCursorMotion(float x, float y, int deltaX, int deltaY)
    {
        bindings.SetMousePosition(x, y);
        foreach (MouseEventHandler handler in platform.mouseEventHandlers)
            handler.OnMouseMove(new MouseEvent((int)x, (int)y, deltaX, deltaY));
    }
}
