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
        if (context == InputContext.Menu && dialog is not ControllerKeyboardDialog && SdlGuiTextInput.DialogText(dialog) == null)
        {
            var code = dialog.ToggleKeyCombinationCode;
            foreach (var command in VrCommands.DialogToggles)
                if (command.Hotkey == code) { toggle = command; break; }
            if (string.IsNullOrEmpty(code) && controllerOpener is { } opener && ReferenceEquals(dialog, opener.Dialog))
                toggle = opener.Command;
        }
        return new Ownership(context, client, dialog, toggle);
    }

    private bool ToggleDialog()
    {
        var client = GameplayClient;
        if (client == null && Frame.Owner.DialogToggle == null) return false;
        foreach (var command in VrCommands.DialogToggles)
        {
            if (Actions[command].Phase != ActionPhase.Pressed) continue;
            var key = HeldKey.Resolve(command.Hotkey!, (GlKeys)(-1));
            if (key.Code is < 0 or >= 240) continue;
            try { InjectControllerKey(key.Event(), true); }
            finally { InjectControllerKey(key.Event(), false); }
            // Never infer a shortcut for a later, unrelated dialog or a nested popup.
            if (client != null && MenuGuiPointer.WorldTarget.InputOwner(client) is { } opened)
                controllerOpener = (client, opened, command);
            return true;
        }
        return false;
    }
}
