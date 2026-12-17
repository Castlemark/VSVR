using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using System.Numerics;

namespace VulkanStory.Game.Input;

// MouseEvent is the stock GUI's local event format. Never forward these events to
// the platform or ScreenManager. Some stock controls read the GUI input getters
// instead of the event, so give those reads the same coordinates during dispatch.
internal static class MenuGuiPointer
{
    [ThreadStatic] private static (int X, int Y, bool Cancel)? sample;
    [ThreadStatic] private static VrDialogWorkspace? activeWorkspace;
    [ThreadStatic] private static GuiDialog? activeModal;
    [ThreadStatic] private static GuiDialog? activeDialog;
    [ThreadStatic] private static WorldGesture? worldGesture;
    [ThreadStatic] private static bool worldDown;
    [ThreadStatic] private static MouseWheelEventArgs? worldWheel;
    [ThreadStatic] private static GuiElement? acceptedControl;
    [ThreadStatic] private static bool frontEndDown;

    internal static bool AllowComposerWheel(GuiComposer composer, MouseWheelEventArgs args) =>
        !ReferenceEquals(worldWheel, args) || (sample is { } point &&
            VrDialogWorkspace.SectionContains(composer, point.X, point.Y));

    internal static void WheelFallback(GuiElement element, ICoreClientAPI api, MouseWheelEventArgs args)
    {
        if (!ReferenceEquals(worldWheel, args)) element.OnMouseWheel(api, args);
    }

    // Called in the stock manager's ordered mouse loops, immediately before dispatch.
    internal static bool ReceivesWorldMouse(GuiDialog dialog)
    {
        if (activeWorkspace is not { } workspace) return dialog.ShouldReceiveMouseEvents();
        if (activeModal != null && !ReferenceEquals(activeModal, dialog)) return false;
        if (activeDialog != null && !ReferenceEquals(activeDialog, dialog)) return false;
        if (worldDown && worldGesture is { Cancelled: true }) return false;
        if (!workspace.Contains(dialog))
            return worldDown && dialog is HudDropItem && dialog.ShouldReceiveMouseEvents();
        if (worldDown) worldGesture?.ReceivedDown(dialog);
        else worldGesture?.ReceivedUp(dialog);
        return true;
    }

    internal sealed class WorldGesture(WorldTarget target, EnumMouseButton button, GuiDialog? dialog,
        GameInputBridge? input = null)
    {
        private readonly Dictionary<GuiDialog, GuiComposer[]> pendingRelease = new(ReferenceEqualityComparer.Instance);
        private bool dispatching;
        private (GuiComposer Composer, GuiElement Element)? heldControl;
        internal bool Cancelled { get; private set; }
        internal EnumMouseButton Button => button;
        internal GuiDialog? Dialog => dialog;
        internal GuiElementSlider? Slider => HeldControl() as GuiElementSlider;

        internal void ReceivedDown(GuiDialog dialog) => pendingRelease.TryAdd(dialog, dialog.Composers.Values.ToArray());
        internal void ReceivedUp(GuiDialog dialog) => pendingRelease.Remove(dialog);

        internal void ObserveControlPress(GuiElement element)
        {
            if (Cancelled || heldControl != null || dialog == null ||
                !pendingRelease.TryGetValue(dialog, out var composers)) return;
            foreach (var composer in composers)
                if (VrControlCapture.Contains(composer, element))
                {
                    heldControl = (composer, element);
                    return;
                }
        }

        internal GuiElement? HeldControl(GuiDialog owner) =>
            ReferenceEquals(dialog, owner) ? HeldControl() : null;

        private GuiElement? HeldControl()
        {
            if (heldControl is not { } held) return null;
            if (!Cancelled && dialog is { } owner && owner.IsOpened() && pendingRelease.ContainsKey(owner) &&
                owner.Composers.Values.Contains(held.Composer) && VrControlCapture.Contains(held.Composer, held.Element))
                return held.Element;
            heldControl = null;
            return null;
        }

        internal void Dispatch(ClientMain client, Action dispatch)
        {
            dispatching = true;
            try
            {
                if (input == null) dispatch();
                else input.WithPointerModifiers(client, dispatch);
            }
            finally
            {
                dispatching = false;
                // A stock down or drag can close its dialog. Clean up only after restoring the keyboard.
                if (Cancelled) CleanUp();
            }
        }

        internal void Press(int x, int y) => target.Button(x, y, down: true, this, dialog);

        internal void Release(int x, int y, bool cancel, GuiDialog? releaseDialog)
        {
            Cancelled = cancel;
            if (dispatching) return;
            try
            {
                if (!cancel) target.Button(x, y, down: false, this, releaseDialog);
            }
            finally { CleanUp(); }
        }

        private void CleanUp()
        {
            // A higher dialog can consume the real release before it reaches
            // the press recipient. Clear only recipients still owed a release.
            foreach (var (dialog, composers) in pendingRelease) target.CancelRelease(dialog, composers, button);
            pendingRelease.Clear();
        }
    }

    internal readonly record struct WorldTarget(GuiManager Manager, VrDialogWorkspace Workspace)
    {
        private static readonly AccessTools.FieldRef<ClientMain, List<GuiDialog>> OpenedDialogs =
            AccessTools.FieldRefAccess<ClientMain, List<GuiDialog>>("OpenedGuis");
        internal static GuiDialog? Modal(ClientMain client) =>
            OpenedDialogs(client).FirstOrDefault(dialog => dialog.CaptureAllInputs());
        internal static GuiDialog? InputOwner(ClientMain client) =>
            Modal(client) ?? OpenedDialogs(client).LastOrDefault(d => d is HudDialogChat { Focused: true } && d.IsOpened())
            ?? OpenedDialogs(client).LastOrDefault(VrDialogWorkspace.Includes);
        internal GuiDialog? ModalDialog => Modal((ClientMain)Manager.World);

        internal bool HasUncapturedDialog()
        {
            var modal = ModalDialog;
            if (!ReferenceEquals(modal, Workspace.Modal)) return true;
            if (modal != null) return false; // The hidden row is not awaiting capture.
            if (Workspace.HasPendingOpen) return true;
            foreach (GuiDialog dialog in OpenedDialogs((ClientMain)Manager.World))
                if (VrDialogWorkspace.Includes(dialog) && dialog.ShouldReceiveRenderEvents() && !Workspace.Contains(dialog))
                    return true;
            return false;
        }

        internal void Move(GuiDialog dialog, int x, int y, int dx, int dy, WorldGesture? drag = null) =>
            Dispatch(new MouseEvent(x, y, dx, dy), Manager.OnMouseMove, dialog, drag);

        internal void Button(int x, int y, bool down, WorldGesture gesture, GuiDialog? dialog) =>
            Dispatch(new MouseEvent(x, y, gesture.Button, 0),
                down ? Manager.OnMouseDown : Manager.OnMouseUp, dialog, gesture, down);

        internal void CancelRelease(GuiDialog dialog, GuiComposer[] pressedComposers, EnumMouseButton button) =>
            Dispatch(-1, -1, true, () =>
            {
                var current = dialog.Composers.Values.ToArray();
                if (pressedComposers.Length == 0 || current.Any(pressedComposers.Contains))
                    dialog.OnMouseUp(new MouseEvent(-1, -1, button, 0));
                // A dialog can replace its composer without closing (full map
                // to minimap). Release the detached controls as well.
                foreach (var composer in pressedComposers)
                    if (!current.Contains(composer)) composer.OnMouseUp(new MouseEvent(-1, -1, button, 0));
            });

        internal void Scroll(GuiDialog dialog, int x, int y, int step)
        {
            var args = new MouseWheelEventArgs { delta = step, deltaPrecise = step, value = step, valuePrecise = step };
            var previous = worldWheel;
            worldWheel = args;
            try
            {
                Dispatch(x, y, false, () =>
                {
                    if (activeModal == null || ReferenceEquals(activeModal, dialog)) dialog.OnMouseWheel(args);
                });
            }
            finally { worldWheel = previous; }
        }

        private void Dispatch(MouseEvent e, Action<MouseEvent> dispatch,
            GuiDialog? dialog, WorldGesture? gesture, bool? down = null)
        {
            var client = (ClientMain)Manager.World;
            // Moves use the live modifiers but must not count as a button release.
            Dispatch(e.X, e.Y, false, () =>
            {
                if (gesture == null) dispatch(e);
                else gesture.Dispatch(client, () => dispatch(e));
            }, down.HasValue ? gesture : null, down == true, dialog);
        }

        private void Dispatch(int x, int y, bool cancel, Action dispatch,
            WorldGesture? gesture = null, bool down = false, GuiDialog? dialog = null)
        {
            var previousWorkspace = activeWorkspace;
            var previousModal = activeModal;
            var previousDialog = activeDialog;
            var previousGesture = worldGesture;
            bool previousDown = worldDown;
            var client = (ClientMain)Manager.World;
            var modal = Modal(client);
            var workspace = Workspace;
            activeWorkspace = workspace;
            activeModal = modal;
            activeDialog = dialog;
            worldGesture = gesture;
            worldDown = down;
            try { WithPointer(x, y, cancel, () => workspace.WithCanvas(client, dispatch), client); }
            finally
            {
                activeWorkspace = previousWorkspace;
                activeModal = previousModal;
                activeDialog = previousDialog;
                worldGesture = previousGesture;
                worldDown = previousDown;
            }
        }
    }

    internal static void RenderWithPointer(GameInputBridge.MenuRay? ray, (int Width, int Height) extent, Action render,
        ClientMain? client = null, bool blocked = false)
    {
        if (ray == null && !blocked) { render(); return; }
        var (x, y) = !blocked && ray?.PanelUv is { } point ? RasterPoint(point, extent) : (-1, -1);
        WithPointer(x, y, false, render, client);
    }

    private static void WithPointer(int x, int y, bool cancel, Action action, ClientMain? client)
    {
        var previous = sample;
        var mouse = (client?.MouseCurrentX ?? 0, client?.MouseCurrentY ?? 0);
        sample = (x, y, cancel);
        if (client != null) (client.MouseCurrentX, client.MouseCurrentY) = (x, y);
        try { action(); }
        finally
        {
            if (client != null) (client.MouseCurrentX, client.MouseCurrentY) = mouse;
            sample = previous;
        }
    }

    internal static (int X, int Y) RasterPoint(Vector2 uv, (int Width, int Height) extent) =>
        (Math.Clamp((int)(uv.X * extent.Width), 0, extent.Width - 1),
         Math.Clamp((int)(uv.Y * extent.Height), 0, extent.Height - 1));

    internal static IEnumerable<(MethodInfo Target, string Prefix)> Bindings()
    {
        foreach (string type in new[] { "Vintagestory.Client.Gui.MainMenuInputAPI", "Vintagestory.Client.NoObf.InputAPI" })
        {
            Type input = AccessTools.TypeByName(type);
            yield return (AccessTools.PropertyGetter(input, "MouseX"), nameof(ReadX));
            yield return (AccessTools.PropertyGetter(input, "MouseY"), nameof(ReadY));
        }
        yield return (AccessTools.Method(typeof(GuiElementSlider), "OnMouseUp"), nameof(CancelSlider));
        yield return (AccessTools.Method(typeof(GuiElementMainMenuCell), nameof(GuiElementMainMenuCell.OnMouseDownOnElement),
            [typeof(MouseEvent), typeof(int)]), nameof(ClaimMenuCellPress));
    }

    internal static void Move(GuiComposer composer, int x, int y, int dx, int dy) =>
        Dispatch(composer, new MouseEvent(x, y, dx, dy), null, false);

    internal static void Scroll(GuiComposer? primary, GuiComposer? secondary, int x, int y, int step)
    {
        var args = new MouseWheelEventArgs { delta = step, deltaPrecise = step, value = step, valuePrecise = step };
        WithPointer(x, y, false, () =>
        {
            if (primary is { Composed: true }) primary.OnMouseWheel(args);
            if (!args.IsHandled && secondary is { Composed: true }) secondary.OnMouseWheel(args);
        }, null);
    }

    internal static bool Button(GuiComposer composer, int x, int y, bool down, bool cancel = false,
        Action<MouseEvent>? press = null) =>
        Button(composer, x, y, down, out _, cancel, press);

    internal static bool Button(GuiComposer composer, int x, int y, bool down, out GuiElement? control,
        bool cancel = false, Action<MouseEvent>? press = null, EnumMouseButton button = EnumMouseButton.Left)
    {
        var e = new MouseEvent(x, y, button, 0);
        var (previous, previousDown) = (acceptedControl, frontEndDown);
        (acceptedControl, frontEndDown) = (null, down);
        try
        {
            Dispatch(composer, e, down, cancel, press);
            control = acceptedControl;
        }
        finally { (acceptedControl, frontEndDown) = (previous, previousDown); }
        return e.Handled;
    }

    internal static void ObserveControlPress(GuiElement control, bool accepted, MouseEvent e)
    {
        if (accepted && IsPrimaryDispatch(e))
        {
            if (worldDown) worldGesture?.ObserveControlPress(control);
            else if (frontEndDown) acceptedControl ??= control;
        }
    }

    internal static bool IsPrimaryDispatch(MouseEvent e) =>
        sample is { Cancel: false } && e.Button == EnumMouseButton.Left;

    private static void Dispatch(GuiComposer composer, MouseEvent e, bool? down, bool cancel,
        Action<MouseEvent>? press = null)
    {
        if (!composer.Composed) return;
        var previous = sample;
        sample = (e.X, e.Y, cancel);
        try
        {
            if (down == true)
            {
                if (press == null) composer.OnMouseDown(e);
                else press(e);
            }
            else if (down == false) composer.OnMouseUp(e);
            else composer.OnMouseMove(e);
        }
        finally { sample = previous; }
    }

    private static bool ReadX(ref int __result)
    {
        if (sample is not { } point) return true;
        __result = point.X;
        return false;
    }

    private static bool ReadY(ref int __result)
    {
        if (sample is not { } point) return true;
        __result = point.Y;
        return false;
    }

    private static void CancelSlider(ref bool ___didChangeValue)
    {
        if (sample is { Cancel: true }) ___didChangeValue = false;
    }

    private static void ClaimMenuCellPress(GuiElementMainMenuCell __instance, MouseEvent __0)
    {
        // Stock list rows act on release but leave the press unhandled.
        if (sample is { Cancel: false } point)
        {
            __0.Handled = true;
            if (frontEndDown && VrMenuCellCapture.At(__instance, (point.X, point.Y)) != null)
                ObserveControlPress(__instance, true, __0);
        }
    }
}
