namespace VulkanStory.Settings;

internal enum VrCategory { Movement, World, Inventory, Hotbar, Interface, Menus, Editing, Creative, Advanced }

internal enum VrActivation { Hold, Axis, Press, ToggleOnStickClick }
internal enum VrExecution { Unavailable, Travel, Pointer, MenuKey, Hotkey, Hotbar }
internal enum VrPermission { Gameplay, Menu, WorldShortcut, DialogToggle }

internal sealed record VrCommand(string Id, string Label, VrActivation Activation = VrActivation.Hold,
    VrExecution Execution = VrExecution.Unavailable, VrPermission Permission = VrPermission.Gameplay,
    string? Hotkey = null, VrControl Standard = 0, VrControl Alternate = 0, int SlotDelta = 0)
{
    internal bool Stick => Activation == VrActivation.Axis;
    internal bool Supported => Execution != VrExecution.Unavailable;
    internal static bool IsKeyboardKey(int code) => code is >= 0 and < 240;
    internal bool DialogToggle => Permission == VrPermission.DialogToggle;
    internal bool InWorldShortcut => DialogToggle || Permission == VrPermission.WorldShortcut;
    internal bool Ui => Permission == VrPermission.Menu;
    internal string Context => Ui ? "Menus" : InWorldShortcut ? "Gameplay and eligible dialogs" : "Gameplay";
    internal bool Accepts(VrControl source) => Supported && source != VrControl.None && Stick == source.IsStick();
    internal int Index { get; private set; } = -1;
    internal int AxisIndex { get; private set; } = -1;
    internal VrCategory Category { get; private set; }

    internal void Register(int index, VrCategory category, int axisIndex)
    {
        if (Index >= 0) throw new InvalidOperationException($"Duplicate command: {Id}");
        (Index, Category) = (index, category);
        AxisIndex = axisIndex;
    }

    internal bool TogglesWhileMoving(VrControl source) => Activation == VrActivation.ToggleOnStickClick &&
        source is VrControl.LeftStickClick or VrControl.RightStickClick;
}

internal static class VrCommands
{
    internal static readonly VrCommand Movement = new("Movement", "Movement", VrActivation.Axis, VrExecution.Travel, Standard: VrControl.LeftStick);
    internal static readonly VrCommand Turning = new("Turning", "Turning", VrActivation.Axis, VrExecution.Travel, Standard: VrControl.RightStick);
    // Preserve the original layout keys even where they differ from the stock hotkey codes.
    internal static readonly VrCommand PrimaryWorld = new("PrimaryWorld", "Primary world action", Hotkey: "primarymouse", Standard: VrControl.PrimaryTrigger);
    internal static readonly VrCommand SecondaryWorld = new("SecondaryWorld", "Secondary world action", Hotkey: "secondarymouse", Standard: VrControl.SecondaryTrigger);
    internal static readonly VrCommand Jump = new("Jump", "Jump", Execution: VrExecution.Travel, Hotkey: "jump", Standard: VrControl.RightA);
    internal static readonly VrCommand Sneak = new("Sneak", "Sneak", Execution: VrExecution.Travel, Hotkey: "sneak", Standard: VrControl.RightB);
    internal static readonly VrCommand Sprint = new("Sprint", "Sprint", VrActivation.ToggleOnStickClick, VrExecution.Travel, Hotkey: "sprint", Standard: VrControl.MovementStickClick);
    internal static readonly VrCommand Inventory = new("Inventory", "Inventory", VrActivation.Press, VrExecution.Hotkey,
        VrPermission.DialogToggle, "inventorydialog", VrControl.RightY, VrControl.LeftY);

    // A stock key name alone is not a dispatch route. Only opt in commands with a consumer.
    private static VrCommand Key(string code, string label) => new(code, label, Hotkey: code);
    private static VrCommand Shortcut(string code, string label) =>
        new(code, label, VrActivation.Press, VrExecution.Hotkey, VrPermission.WorldShortcut, code);
    private static VrCommand Dialog(string code, string label, VrControl standard = 0) =>
        new(code, label, VrActivation.Press, VrExecution.Hotkey, VrPermission.DialogToggle, code, standard);
    internal static readonly VrCommand Pause = Dialog("escapemenudialog", "Pause menu", VrControl.LeftMenu);
    internal static readonly VrCommand WorldMap = Dialog("worldmapdialog", "World map", VrControl.RightMenu);
    internal static readonly VrCommand Character = Dialog("characterdialog", "Character inventory");
    private static VrCommand Ui(string id, string label, bool stick = false, string? hotkey = null) =>
        new(id, label, stick ? VrActivation.Axis : VrActivation.Hold, Permission: VrPermission.Menu, Hotkey: hotkey);
    private static VrCommand Pointer(string id, string label, string? hotkey = null) =>
        new(id, label, Execution: VrExecution.Pointer, Permission: VrPermission.Menu, Hotkey: hotkey);

    // 1.22.7 HotkeyManager defaults, inventory and bundled game systems, plus direct input commands.
    internal static readonly VrCommand Scroll = new("Scroll", "Scroll", VrActivation.Axis, VrExecution.Pointer,
        VrPermission.Menu, Standard: VrControl.LeftStick);
    internal static readonly VrCommand PrimaryClick = Pointer("PrimaryClick", "Primary click");
    internal static readonly VrCommand SecondaryClick = Pointer("SecondaryClick", "Secondary click") with { Standard = VrControl.LeftBumper };
    internal static readonly VrCommand MiddleClick = Pointer("MiddleClick", "Middle click");
    internal static readonly VrCommand ShiftClick = Pointer("shift", "Shift-click modifier", "shift");
    internal static readonly VrCommand CtrlClick = Pointer("ctrl", "Ctrl-click modifier", "ctrl");
    internal static readonly VrCommand Confirm = new("Confirm", "Confirm / Enter", VrActivation.Press, VrExecution.MenuKey, VrPermission.Menu);
    internal static readonly VrCommand Back = new("Cancel", "Back / Escape", VrActivation.Press, VrExecution.MenuKey, VrPermission.Menu);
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
        Shortcut("dropitem", "Drop one item"), Shortcut("dropitems", "Drop stack")),
        .. Group(VrCategory.Hotbar,
        new("PreviousSlot", "Previous hotbar slot", VrActivation.Press, VrExecution.Hotbar, VrPermission.WorldShortcut, SlotDelta: 1),
        new("NextSlot", "Next hotbar slot", VrActivation.Press, VrExecution.Hotbar, VrPermission.WorldShortcut, SlotDelta: -1)),
        .. Group(VrCategory.Hotbar, Enumerable.Range(1, 14).Select(i => Shortcut($"hotbarslot{i}",
            i <= 10 ? $"Hotbar slot {i}" : $"Backpack slot {i - 10}")).ToArray()),
        .. Group(VrCategory.Interface, Pause,
        Key("togglemousecontrol", "Lock / unlock cursor"), Key("togglehud", "Toggle HUD"),
        Key("coordinateshud", "Distance to spawn"), Key("blockinfohud", "Block and entity info"),
        Key("blockinteractionhelp", "Interaction help"), Key("cyclecamera", "Cycle camera"),
        Key("zoomin", "Camera zoom in"), Key("zoomout", "Camera zoom out"),
        Shortcut("worldmaphud", "Toggle minimap"), Key("minimapposition", "Minimap position"),
        WorldMap, Dialog("journal", "Journal"),
        Dialog("handbook", "Survival handbook"), Shortcut("selectionhandbook", "Handbook for selection"),
        Key("timeswitch", "Time switch"), Dialog("macroeditor", "Macro editor"),
        Dialog("chatdialog", "Toggle chat"), Shortcut("beginchat", "Begin chat"),
        Key("beginclientcommand", "Begin client command"), Key("beginservercommand", "Begin server command")),

        .. Group(VrCategory.Menus, Ui("Pointer", "Move pointer", true), Scroll, PrimaryClick, SecondaryClick,
        MiddleClick, Ui("ScrollUp", "Scroll up"), Ui("ScrollDown", "Scroll down"),
        ShiftClick, CtrlClick,
        Ui("creativesearch", "Creative inventory search", hotkey: "creativesearch"),
        Confirm, Back,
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
    internal static readonly VrCommand[] Shortcuts = All.Where(command => command.InWorldShortcut).ToArray();

}
