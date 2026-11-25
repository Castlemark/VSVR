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
    [ThreadStatic] private static WorldGesture? worldGesture;
    [ThreadStatic] private static bool worldDown;
    [ThreadStatic] private static MouseWheelEventArgs? worldWheel;

    internal static bool AllowComposerWheel(GuiComposer composer, MouseWheelEventArgs args) =>
        !ReferenceEquals(worldWheel, args) || (sample is { } point &&
            composer is { Composed: true, Enabled: true } && composer.Bounds.PointInside(point.X, point.Y));

    internal static void WheelFallback(GuiElement element, ICoreClientAPI api, MouseWheelEventArgs args)
    {
        if (!ReferenceEquals(worldWheel, args)) element.OnMouseWheel(api, args);
    }

    // Called in the stock manager's ordered mouse loops, immediately before dispatch.
    internal static bool ReceivesWorldMouse(GuiDialog dialog)
    {
        if (activeWorkspace is not { } workspace) return dialog.ShouldReceiveMouseEvents();
        if (worldDown && worldGesture is { Cancelled: true }) return false;
        if (!workspace.Contains(dialog))
            return worldDown && dialog is HudDropItem && dialog.ShouldReceiveMouseEvents();
        if (worldDown) worldGesture?.ReceivedDown(dialog);
        else worldGesture?.ReceivedUp(dialog);
        return true;
    }

    internal sealed class WorldGesture(WorldTarget target, EnumMouseButton button)
    {
        private readonly List<GuiDialog> pendingRelease = [];
        private bool dispatchingDown;
        internal bool Cancelled { get; private set; }
        internal EnumMouseButton Button => button;

        internal void ReceivedDown(GuiDialog dialog) => pendingRelease.Add(dialog);
        internal void ReceivedUp(GuiDialog dialog) => pendingRelease.Remove(dialog);

        internal void Press(int x, int y)
        {
            dispatchingDown = true;
            try { target.Button(x, y, down: true, this); }
            finally
            {
                dispatchingDown = false;
                if (Cancelled) CleanUp();
            }
        }

        internal void Release(int x, int y, bool cancel)
        {
            Cancelled = cancel;
            if (dispatchingDown) return; // A stock press handler can close a dialog.
            try
            {
                if (!cancel) target.Button(x, y, down: false, this);
            }
            finally { CleanUp(); }
        }

        private void CleanUp()
        {
            // A higher dialog can consume the real release before it reaches
            // the press recipient. Clear only recipients still owed a release.
            foreach (GuiDialog dialog in pendingRelease) target.CancelRelease(dialog, button);
            pendingRelease.Clear();
        }
    }

    internal readonly record struct WorldTarget(GuiManager Manager, VrDialogWorkspace Workspace)
    {
        private static readonly AccessTools.FieldRef<ClientMain, List<GuiDialog>> OpenedDialogs =
            AccessTools.FieldRefAccess<ClientMain, List<GuiDialog>>("OpenedGuis");
        private static readonly AccessTools.FieldRef<ClientMain, List<GuiDialog>> LoadedDialogs =
            AccessTools.FieldRefAccess<ClientMain, List<GuiDialog>>("LoadedGuis");

        internal bool HasUncapturedDialog()
        {
            foreach (GuiDialog dialog in OpenedDialogs((ClientMain)Manager.World))
                if (VrDialogWorkspace.Includes(dialog) && dialog.ShouldReceiveRenderEvents() && !Workspace.Contains(dialog))
                    return true;
            return false;
        }

        internal void Move(int x, int y, int dx, int dy) =>
            Dispatch(new MouseEvent(x, y, dx, dy), false, Manager.OnMouseMove);

        internal void Button(int x, int y, bool down, WorldGesture gesture) =>
            Dispatch(new MouseEvent(x, y, gesture.Button, 0), false,
                down ? Manager.OnMouseDown : Manager.OnMouseUp, gesture, down);

        internal void CancelRelease(GuiDialog dialog, EnumMouseButton button) =>
            Dispatch(new MouseEvent(-1, -1, button, 0), true, dialog.OnMouseUp);

        internal void Scroll(int x, int y, int step)
        {
            var args = new MouseWheelEventArgs { delta = step, deltaPrecise = step, value = step, valuePrecise = step };
            var client = (ClientMain)Manager.World;
            var workspace = Workspace;
            var previous = worldWheel;
            worldWheel = args;
            try
            {
                Dispatch(x, y, false, () =>
                {
                    // Keep the stock modal priority and loaded GUI order, but
                    // never run the desktop wheel's off-target fallback pass.
                    var modal = OpenedDialogs(client).FirstOrDefault(d => workspace.Contains(d) && d.CaptureAllInputs());
                    if (modal != null)
                    {
                        if (Hits(modal)) modal.OnMouseWheel(args);
                        return;
                    }
                    foreach (var dialog in LoadedDialogs(client).ToArray())
                    {
                        if (!workspace.Contains(dialog) || !Hits(dialog)) continue;
                        dialog.OnMouseWheel(args);
                        if (args.IsHandled) break;
                    }
                });
            }
            finally { worldWheel = previous; }

            bool Hits(GuiDialog dialog) => dialog.Composers.Values.Any(section =>
                section is { Composed: true, Enabled: true } && section.Bounds.PointInside(x, y));
        }

        private void Dispatch(MouseEvent e, bool cancel, Action<MouseEvent> dispatch,
            WorldGesture? gesture = null, bool down = false) =>
            Dispatch(e.X, e.Y, cancel, () => dispatch(e), gesture, down);

        private void Dispatch(int x, int y, bool cancel, Action dispatch,
            WorldGesture? gesture = null, bool down = false)
        {
            var previous = sample;
            var previousWorkspace = activeWorkspace;
            var previousGesture = worldGesture;
            bool previousDown = worldDown;
            var client = (ClientMain)Manager.World;
            var mouse = (client.MouseCurrentX, client.MouseCurrentY);
            sample = (x, y, cancel);
            activeWorkspace = Workspace;
            worldGesture = gesture;
            worldDown = down;
            (client.MouseCurrentX, client.MouseCurrentY) = (x, y);
            try { VrDialogWorkspace.WithCanvas(client, dispatch); }
            finally
            {
                (client.MouseCurrentX, client.MouseCurrentY) = mouse;
                activeWorkspace = previousWorkspace;
                worldGesture = previousGesture;
                worldDown = previousDown;
                sample = previous;
            }
        }
    }

    internal static void RenderWithPointer(GameInputBridge.MenuRay? ray, (int Width, int Height) extent, Action render)
    {
        if (ray is not { } pointer) { render(); return; }
        var previous = sample;
        var (x, y) = pointer.PanelUv is { } point ? RasterPoint(point, extent) : (-1, -1);
        sample = (x, y, false);
        try { render(); }
        finally { sample = previous; }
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

    internal static bool Button(GuiComposer composer, int x, int y, bool down, bool cancel = false,
        Action<MouseEvent>? press = null)
    {
        var e = new MouseEvent(x, y, EnumMouseButton.Left, 0);
        Dispatch(composer, e, down, cancel, press);
        return e.Handled;
    }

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

    private static void ClaimMenuCellPress(MouseEvent __0)
    {
        // Stock list rows act on release but leave the press unhandled.
        if (sample is { Cancel: false }) __0.Handled = true;
    }
}
