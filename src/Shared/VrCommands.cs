namespace VulkanStory.Settings;

internal enum VrCategory { Movement, World, Inventory, Hotbar, Interface, Menus, Editing, Creative, Advanced }

internal sealed record VrCommand(string Id, string Label, bool Stick = false, string Context = "Gameplay",
    string? Hotkey = null, VrControl Standard = 0, VrControl Alternate = 0, bool DialogToggle = false)
{
    internal bool Ui => Context == VrCommands.UiContext;
    internal bool Accepts(VrControl source) => source != VrControl.None && Stick == source.IsStick();
    internal int Index { get; private set; } = -1;
    internal int AxisIndex { get; private set; } = -1;
    internal VrCategory Category { get; private set; }

    internal void Register(int index, VrCategory category, int axisIndex)
    {
        if (Index >= 0) throw new InvalidOperationException($"Duplicate command: {Id}");
        (Index, Category) = (index, category);
        AxisIndex = axisIndex;
    }

    internal VrBinding? Default(VrDevice device)
    {
        var supported = VrControls.Supported(device.Profile ?? "");
        if (supported == VrControl.None) supported = device.Available;
        if (this == VrCommands.Sprint)
        {
            if ((device.Available & device.Physical(Standard)) != 0) return new VrBinding(Standard.ToString());
            return (device.Available & VrControl.RightX) != 0 ? new VrBinding(nameof(VrControl.RightX)) :
                (device.Available & VrControl.LeftX) != 0 ? new VrBinding(nameof(VrControl.LeftX)) : null;
        }
        if (Ui) supported |= device.ForCommand(this).Available;
        var source = (supported & device.Physical(Standard)) != 0 ? Standard : Alternate;
        return (supported & device.Physical(source)) != 0 ? new VrBinding(source.ToString()) : null;
    }
}

internal static class VrCommands
{
    internal static readonly VrCommand Movement = new("Movement", "Movement", true, Standard: VrControl.LeftStick);
    internal static readonly VrCommand Turning = new("Turning", "Turning", true, Standard: VrControl.RightStick);
    // Preserve the original layout keys even where they differ from the stock hotkey codes.
    internal static readonly VrCommand PrimaryWorld = new("PrimaryWorld", "Primary world action", Hotkey: "primarymouse", Standard: VrControl.PrimaryTrigger);
    internal static readonly VrCommand SecondaryWorld = new("SecondaryWorld", "Secondary world action", Hotkey: "secondarymouse", Standard: VrControl.SecondaryTrigger);
    internal static readonly VrCommand Jump = new("Jump", "Jump", Hotkey: "jump", Standard: VrControl.RightA);
    internal static readonly VrCommand Sneak = new("Sneak", "Sneak", Hotkey: "sneak", Standard: VrControl.RightB);
    internal static readonly VrCommand Sprint = new("Sprint", "Sprint", Hotkey: "sprint", Standard: VrControl.MovementStickClick);
    internal static readonly VrCommand Inventory = new("Inventory", "Inventory", Hotkey: "inventorydialog", Standard: VrControl.RightY, Alternate: VrControl.LeftY, DialogToggle: true);

    internal const string UiContext = "UI";
    private static VrCommand Key(string code, string label) => new(code, label, Hotkey: code);
    private static VrCommand Dialog(string code, string label, VrControl standard = 0) =>
        new(code, label, Hotkey: code, Standard: standard, DialogToggle: true);
    internal static readonly VrCommand Pause = Dialog("escapemenudialog", "Pause menu", VrControl.LeftMenu);
    internal static readonly VrCommand WorldMap = Dialog("worldmapdialog", "World map", VrControl.RightMenu);
    internal static readonly VrCommand Character = Dialog("characterdialog", "Character inventory");
    private static VrCommand Ui(string id, string label, bool stick = false, string? hotkey = null) =>
        new(id, label, stick, UiContext, hotkey);

    // 1.22.7 HotkeyManager defaults, inventory and bundled game systems, plus direct input commands.
    internal static readonly VrCommand Scroll = Ui("Scroll", "Scroll", true) with { Standard = VrControl.LeftStick };
    internal static readonly VrCommand PrimaryClick = Ui("PrimaryClick", "Primary click");
    internal static readonly VrCommand SecondaryClick = Ui("SecondaryClick", "Secondary click") with { Standard = VrControl.LeftBumper };
    internal static readonly VrCommand[] Common =
        [Movement, Turning, Jump, Sneak, Sprint, Inventory, Pause, WorldMap, PrimaryWorld, SecondaryWorld, PrimaryClick, SecondaryClick, Scroll];

    private static int nextIndex;
    internal static int AxisCount { get; private set; }
    private static VrCommand[] Group(VrCategory category, params VrCommand[] commands)
    {
        foreach (var command in commands) command.Register(nextIndex++, category, command.Stick ? AxisCount++ : -1);
        return commands;
    }

    internal static readonly VrCommand[] All =
    [
        .. Group(VrCategory.Movement, Movement, Turning, Jump, Sneak, Sprint,
        Key("walkforward", "Walk forward"), Key("walkbackward", "Walk backward"),
        Key("walkleft", "Walk left"), Key("walkright", "Walk right"),
        new("TurnLeft", "Turn left"), new("TurnRight", "Turn right"),
        new("LookUp", "Look up"), new("LookDown", "Look down"),
        new("Up", "Ascend / swim up"), new("Down", "Descend / swim down"),
        new("Glide", "Glide"), Key("sitdown", "Sit down")),
        .. Group(VrCategory.World, PrimaryWorld, SecondaryWorld,
        Key("middlemouse", "Middle mouse button"), Key("pickblock", "Pick block"),
        Key("toolmodeselect", "Select tool mode"), Key("fliphandslots", "Swap hands")),
        .. Group(VrCategory.Inventory, Inventory, Character,
        Key("dropitem", "Drop one item"), Key("dropitems", "Drop stack")),
        .. Group(VrCategory.Hotbar,
        new("PreviousSlot", "Previous hotbar slot"), new("NextSlot", "Next hotbar slot")),
        .. Group(VrCategory.Hotbar, Enumerable.Range(1, 14).Select(i => Key($"hotbarslot{i}",
            i <= 10 ? $"Hotbar slot {i}" : $"Backpack slot {i - 10}")).ToArray()),
        .. Group(VrCategory.Interface, Pause,
        Key("togglemousecontrol", "Lock / unlock cursor"), Key("togglehud", "Toggle HUD"),
        Key("coordinateshud", "Distance to spawn"), Key("blockinfohud", "Block and entity info"),
        Key("blockinteractionhelp", "Interaction help"), Key("cyclecamera", "Cycle camera"),
        Key("zoomin", "Camera zoom in"), Key("zoomout", "Camera zoom out"),
        Key("worldmaphud", "Toggle minimap"), Key("minimapposition", "Minimap position"),
        WorldMap, Dialog("journal", "Journal"),
        Dialog("handbook", "Survival handbook"), Key("selectionhandbook", "Handbook for selection"),
        Key("timeswitch", "Time switch"), Dialog("macroeditor", "Macro editor"),
        Dialog("chatdialog", "Toggle chat"), Key("beginchat", "Begin chat"),
        Key("beginclientcommand", "Begin client command"), Key("beginservercommand", "Begin server command")),

        .. Group(VrCategory.Menus, Ui("Pointer", "Move pointer", true), Scroll, PrimaryClick, SecondaryClick,
        Ui("MiddleClick", "Middle click"), Ui("ScrollUp", "Scroll up"), Ui("ScrollDown", "Scroll down"),
        Ui("shift", "Shift-click modifier", hotkey: "shift"), Ui("ctrl", "Ctrl-click modifier", hotkey: "ctrl"),
        Ui("creativesearch", "Creative inventory search", hotkey: "creativesearch"),
        Ui("Confirm", "Confirm / Enter"), Ui("Cancel", "Back / Escape"),
        Ui("NextFocus", "Next focus / Tab"), Ui("PreviousFocus", "Previous focus / Shift-Tab"),
        Ui("Left", "Navigate left"), Ui("Right", "Navigate right"),
        Ui("UpArrow", "Navigate up"), Ui("DownArrow", "Navigate down"),
        Ui("PageUp", "Page up"), Ui("PageDown", "Page down"),
        Ui("Home", "Home"), Ui("End", "End")),
        .. Group(VrCategory.Editing,
        Ui("Backspace", "Backspace"), Ui("Delete", "Delete"),
        Ui("SelectAll", "Select all"), Ui("Copy", "Copy"), Ui("Cut", "Cut"), Ui("Paste", "Paste"),
        Ui("Undo", "Undo"), Ui("Redo", "Redo"),
        Ui("PreviousWord", "Previous word"), Ui("NextWord", "Next word"),
        Ui("DeletePreviousWord", "Delete previous word"), Ui("DeleteNextWord", "Delete next word")),

        .. Group(VrCategory.Creative, Key("fly", "Toggle flight"), Key("cycleflymodes", "Cycle flight modes"),
        Key("decspeed", "Decrease speed by 1"), Key("incspeed", "Increase speed by 1"),
        Key("decspeedfrac", "Decrease speed by 0.1"), Key("incspeedfrac", "Increase speed by 0.1"),
        Key("rendermetablocks", "Show meta blocks"), Key("worldedit", "World edit"),
        Key("worldeditcopy", "World edit copy"), Key("worldeditundo", "World edit undo")),
        .. Group(VrCategory.Advanced,
        Key("togglefullscreen", "Toggle fullscreen"), Key("screenshot", "Screenshot"),
        Key("megascreenshot", "Mega screenshot"), Key("fpsgraph", "FPS graph"),
        Key("debugscreenandgraph", "Debug screen and FPS graph"), Key("tickprofiler", "Tick profiler"),
        Key("reloadworld", "Reload world"), Key("reloadshaders", "Reload shaders"),
        Key("reloadtextures", "Reload textures"), Key("compactheap", "Compact heap"),
        Key("recomposeallguis", "Recompose dialogs"), Key("cycledialogoutlines", "Cycle dialog outlines"))
    ];

    internal static readonly VrCommand[] DialogToggles = All.Where(command => command.DialogToggle).ToArray();

}
