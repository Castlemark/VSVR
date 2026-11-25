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
    internal static VrDialogWorkspace? ActiveWorkspace => activeWorkspace;

    internal readonly record struct WorldTarget(GuiManager Manager, VrDialogWorkspace Workspace)
    {
        internal void Move(int x, int y, int dx, int dy) =>
            Dispatch(new MouseEvent(x, y, dx, dy), false, Manager.OnMouseMove);

        internal bool Button(int x, int y, bool down, bool cancel = false)
        {
            var e = new MouseEvent(x, y, EnumMouseButton.Left, 0);
            Dispatch(e, cancel, down ? Manager.OnMouseDown : Manager.OnMouseUp);
            return e.Handled;
        }

        private void Dispatch(MouseEvent e, bool cancel, Action<MouseEvent> dispatch)
        {
            var previous = sample;
            var previousWorkspace = activeWorkspace;
            var client = (ClientMain)Manager.World;
            var mouse = (client.MouseCurrentX, client.MouseCurrentY);
            sample = (e.X, e.Y, cancel);
            activeWorkspace = Workspace;
            (client.MouseCurrentX, client.MouseCurrentY) = (e.X, e.Y);
            try { VrDialogWorkspace.WithCanvas(client, () => dispatch(e)); }
            finally
            {
                (client.MouseCurrentX, client.MouseCurrentY) = mouse;
                activeWorkspace = previousWorkspace;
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
