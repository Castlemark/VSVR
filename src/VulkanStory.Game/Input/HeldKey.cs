using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game.Input;

/// <summary>Exact game hotkey mapping retained until its matching synthetic release is sent.</summary>
internal readonly record struct HeldKey(int Code, bool Alt, bool Ctrl, bool Shift)
{
    internal static HeldKey Resolve(string action, GlKeys fallback)
    {
        var hotkeys = ScreenManager.hotkeyManager?.HotKeys;
        if (hotkeys != null && hotkeys.ContainsKey(action) && hotkeys[action].CurrentMapping is { } key)
            return new(key.KeyCode, key.Alt, key.Ctrl, key.Shift);
        return new((int)fallback, false, false, false);
    }

    internal KeyEvent Event() => new() { KeyCode = Code, AltPressed = Alt, CtrlPressed = Ctrl, ShiftPressed = Shift };
}
