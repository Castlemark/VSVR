namespace VulkanStory.Settings;

internal sealed record VrCommand(string Id, string Label, bool Stick = false, string Context = "Gameplay",
    string? Hotkey = null)
{
    internal bool Accepts(VrControl source) => source != VrControl.None &&
        Stick == (source is VrControl.LeftStick or VrControl.RightStick);

    internal VrBinding? Default(VrDevice device)
    {
        var supported = VrDevice.Supported(device.Profile ?? "");
        if (supported == VrControl.None) supported = device.Available;
        var source = Id switch
        {
            "Movement" => VrControl.LeftStick,
            "Turning" => VrControl.RightStick,
            "PrimaryWorld" => VrControl.RightTrigger,
            "SecondaryWorld" => VrControl.LeftTrigger,
            "SecondaryClick" => VrControl.LeftBumper,
            "Scroll" => VrControl.LeftStick,
            "Jump" => VrControl.RightA,
            "Sneak" => VrControl.RightB,
            "Sprint" => (supported & VrControl.RightX) != 0 ? VrControl.RightX : VrControl.LeftX,
            "Inventory" => (supported & VrControl.RightY) != 0 ? VrControl.RightY : VrControl.LeftY,
            _ => VrControl.None
        };
        if (Id is "SecondaryClick" or "Scroll") supported |= device.ForCommand(this).Available;
        return (supported & source) != 0 ? new VrBinding(source.ToString()) : null;
    }
}

internal static class VrCommands
{
    internal static readonly VrCommand Movement = new("Movement", "Movement", true);
    internal static readonly VrCommand Turning = new("Turning", "Turning", true);
    // Preserve the original layout keys even where they differ from the stock hotkey codes.
    internal static readonly VrCommand PrimaryWorld = new("PrimaryWorld", "Primary world action", Hotkey: "primarymouse");
    internal static readonly VrCommand SecondaryWorld = new("SecondaryWorld", "Secondary world action", Hotkey: "secondarymouse");
    internal static readonly VrCommand Jump = new("Jump", "Jump", Hotkey: "jump");
    internal static readonly VrCommand Sneak = new("Sneak", "Sneak", Hotkey: "sneak");
    internal static readonly VrCommand Sprint = new("Sprint", "Sprint", Hotkey: "sprint");
    internal static readonly VrCommand Inventory = new("Inventory", "Inventory", Hotkey: "inventorydialog");

    internal const string UiContext = "UI";
    private static VrCommand Key(string code, string label) => new(code, label, Hotkey: code);
    private static VrCommand Ui(string id, string label, bool stick = false, string? hotkey = null) =>
        new(id, label, stick, UiContext, hotkey);

    // 1.22.7 HotkeyManager defaults, inventory and bundled game systems, plus direct input commands.
    internal static readonly VrCommand[] All =
    [
        Movement, Turning, PrimaryWorld, SecondaryWorld, Jump, Sneak, Sprint, Inventory,
        Key("walkforward", "Walk forward"), Key("walkbackward", "Walk backward"),
        Key("walkleft", "Walk left"), Key("walkright", "Walk right"),
        new("TurnLeft", "Turn left"), new("TurnRight", "Turn right"),
        new("LookUp", "Look up"), new("LookDown", "Look down"),
        new("Up", "Ascend / swim up"), new("Down", "Descend / swim down"),
        new("Glide", "Glide"), Key("sitdown", "Sit down"),
        Key("middlemouse", "Middle mouse button"), Key("pickblock", "Pick block"),
        Key("toolmodeselect", "Select tool mode"), Key("fliphandslots", "Swap hands"),
        Key("dropitem", "Drop one item"), Key("dropitems", "Drop stack"),
        new("PreviousSlot", "Previous hotbar slot"), new("NextSlot", "Next hotbar slot"),
        .. Enumerable.Range(1, 14).Select(i => Key($"hotbarslot{i}",
            i <= 10 ? $"Hotbar slot {i}" : $"Backpack slot {i - 10}")),
        Key("characterdialog", "Character inventory"), Key("escapemenudialog", "Pause menu"),
        Key("togglemousecontrol", "Lock / unlock cursor"), Key("togglehud", "Toggle HUD"),
        Key("coordinateshud", "Distance to spawn"), Key("blockinfohud", "Block and entity info"),
        Key("blockinteractionhelp", "Interaction help"), Key("cyclecamera", "Cycle camera"),
        Key("zoomin", "Camera zoom in"), Key("zoomout", "Camera zoom out"),
        Key("worldmaphud", "Toggle minimap"), Key("minimapposition", "Minimap position"),
        Key("worldmapdialog", "World map"), Key("journal", "Journal"),
        Key("handbook", "Survival handbook"), Key("selectionhandbook", "Handbook for selection"),
        Key("timeswitch", "Time switch"), Key("macroeditor", "Macro editor"),
        Key("chatdialog", "Toggle chat"), Key("beginchat", "Begin chat"),
        Key("beginclientcommand", "Begin client command"), Key("beginservercommand", "Begin server command"),

        Ui("Pointer", "Move pointer", true), Ui("Scroll", "Scroll", true),
        Ui("PrimaryClick", "Primary click"), Ui("SecondaryClick", "Secondary click"),
        Ui("MiddleClick", "Middle click"), Ui("ScrollUp", "Scroll up"), Ui("ScrollDown", "Scroll down"),
        Ui("shift", "Shift-click modifier", hotkey: "shift"), Ui("ctrl", "Ctrl-click modifier", hotkey: "ctrl"),
        Ui("creativesearch", "Creative inventory search", hotkey: "creativesearch"),
        Ui("Confirm", "Confirm / Enter"), Ui("Cancel", "Back / Escape"),
        Ui("NextFocus", "Next focus / Tab"), Ui("PreviousFocus", "Previous focus / Shift-Tab"),
        Ui("Left", "Navigate left"), Ui("Right", "Navigate right"),
        Ui("UpArrow", "Navigate up"), Ui("DownArrow", "Navigate down"),
        Ui("PageUp", "Page up"), Ui("PageDown", "Page down"),
        Ui("Home", "Home"), Ui("End", "End"),
        Ui("Backspace", "Backspace"), Ui("Delete", "Delete"),
        Ui("SelectAll", "Select all"), Ui("Copy", "Copy"), Ui("Cut", "Cut"), Ui("Paste", "Paste"),
        Ui("Undo", "Undo"), Ui("Redo", "Redo"),
        Ui("PreviousWord", "Previous word"), Ui("NextWord", "Next word"),
        Ui("DeletePreviousWord", "Delete previous word"), Ui("DeleteNextWord", "Delete next word"),

        Key("fly", "Toggle flight"), Key("cycleflymodes", "Cycle flight modes"),
        Key("decspeed", "Decrease speed by 1"), Key("incspeed", "Increase speed by 1"),
        Key("decspeedfrac", "Decrease speed by 0.1"), Key("incspeedfrac", "Increase speed by 0.1"),
        Key("rendermetablocks", "Show meta blocks"), Key("worldedit", "World edit"),
        Key("worldeditcopy", "World edit copy"), Key("worldeditundo", "World edit undo"),
        Key("togglefullscreen", "Toggle fullscreen"), Key("screenshot", "Screenshot"),
        Key("megascreenshot", "Mega screenshot"), Key("fpsgraph", "FPS graph"),
        Key("debugscreenandgraph", "Debug screen and FPS graph"), Key("tickprofiler", "Tick profiler"),
        Key("reloadworld", "Reload world"), Key("reloadshaders", "Reload shaders"),
        Key("reloadtextures", "Reload textures"), Key("compactheap", "Compact heap"),
        Key("recomposeallguis", "Recompose dialogs"), Key("cycledialogoutlines", "Cycle dialog outlines")
    ];
}
