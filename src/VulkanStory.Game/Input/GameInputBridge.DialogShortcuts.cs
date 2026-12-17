using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    private (ClientMain Client, GuiDialog Dialog, VrCommand Command)? controllerOpener;

    private Ownership? DialogOwner(ClientMain client, InputContext context)
    {
        var dialog = MenuGuiPointer.WorldTarget.InputOwner(client);
        if (controllerOpener is { } prior && (prior.Client != client || !prior.Dialog.IsOpened() || dialog == null))
            controllerOpener = null;
        if (dialog == null) return null;
        VrCommand? toggle = null;
        bool shortcuts = context == InputContext.Menu && dialog is not (ControllerKeyboardDialog or HudDialogChat) &&
            SdlGuiTextInput.DialogText(dialog) == null;
        if (shortcuts)
        {
            var code = dialog.ToggleKeyCombinationCode;
            foreach (var command in VrCommands.DialogToggles)
                if (command.Hotkey == code) { toggle = command; break; }
            if (string.IsNullOrEmpty(code) && controllerOpener is { } opener && ReferenceEquals(dialog, opener.Dialog))
                toggle = opener.Command;
        }
        bool activeWorld = context == InputContext.Menu && !client.IsPaused && !dialog.CaptureAllInputs();
        return new Ownership(context, client, dialog, toggle, shortcuts && activeWorld, activeWorld);
    }

    private enum ShortcutResult { None, Dispatched, OwnerChanged }

    private ShortcutResult DispatchShortcuts()
    {
        if (Actions[VrCommands.Back].Phase == ActionPhase.Pressed)
            return Send(new((int)GlKeys.Escape, false, false, false));
        if (Actions[VrCommands.Confirm].Phase == ActionPhase.Pressed)
            return Send(new((int)GlKeys.Enter, false, false, false));
        if (Frame.Owner.Owner is not ClientMain client) return ShortcutResult.None;
        var result = ShortcutResult.None;
        foreach (var command in VrCommands.Shortcuts)
        {
            if (Actions[command].Phase != ActionPhase.Pressed) continue;
            if (command.SlotDelta != 0)
            {
                // Use the hotbar's own wrap and off-hand rules, not the hovered panel's wheel.
                if (client.api.OpenedGuis.OfType<HudHotbar>().FirstOrDefault() is not { } hotbar) continue;
                hotbar.moveToHotbarSlot(command.SlotDelta);
                result = ShortcutResult.Dispatched;
                continue;
            }
            var key = HeldKey.Resolve(command.Hotkey!, (GlKeys)(-1));
            if (!VrCommand.IsKeyboardKey(key.Code)) continue;
            result = Send(key, command);
            if (result == ShortcutResult.OwnerChanged) break;
        }
        return result;
    }

    private ShortcutResult Send(HeldKey key, VrCommand? command = null)
    {
        TapControllerKey(key);
        var next = CurrentOwner(Frame.Tracking, RuntimeControl.VrCapture.Read() != null);
        if (next == Frame.Owner) return ShortcutResult.Dispatched;
        if (command is { DialogToggle: true } && command != Frame.Owner.DialogToggle &&
            next.Owner is ClientMain client && next.Content is GuiDialog opened && opened != Frame.Owner.Content &&
            string.IsNullOrEmpty(opened.ToggleKeyCombinationCode))
            controllerOpener = (client, opened, command);
        return ShortcutResult.OwnerChanged;
    }
}
