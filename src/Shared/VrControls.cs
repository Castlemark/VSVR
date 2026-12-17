namespace VulkanStory.Settings;

[Flags]
internal enum VrControl : ulong
{
    None = 0,
    LeftStick = 1, RightStick = 2,
    LeftTrigger = 4, RightTrigger = 8,
    LeftSelect = 16, RightSelect = 32,
    LeftBumper = 64, RightBumper = 128,
    RightA = 256, RightB = 512, LeftX = 1024, LeftY = 2048,
    RightX = 4096, RightY = 8192,
    LeftMenu = 16384, RightMenu = 32768,
    LeftSqueeze = 65536, RightSqueeze = 131072,
    LeftStickClick = 262144, RightStickClick = 524288,
    PrimaryTrigger = 1048576, SecondaryTrigger = 2097152,
    MovementStickClick = 4194304, TurningStickClick = 8388608,
    LeftDpadUp = 1UL << 24, LeftDpadDown = 1UL << 25, LeftDpadLeft = 1UL << 26, LeftDpadRight = 1UL << 27,
    LeftSqueezeClick = 1UL << 28, RightSqueezeClick = 1UL << 29,
    LeftTriggerClick = 1UL << 30, RightTriggerClick = 1UL << 31,
    LeftDpadUpTouch = 1UL << 32, LeftDpadDownTouch = 1UL << 33,
    LeftDpadLeftTouch = 1UL << 34, LeftDpadRightTouch = 1UL << 35,
    RightATouch = 1UL << 36, RightBTouch = 1UL << 37, RightXTouch = 1UL << 38, RightYTouch = 1UL << 39,
    LeftMenuTouch = 1UL << 40, RightMenuTouch = 1UL << 41,
    LeftBumperTouch = 1UL << 42, RightBumperTouch = 1UL << 43,
    LeftSqueezeTouch = 1UL << 44, RightSqueezeTouch = 1UL << 45,
    LeftTriggerTouch = 1UL << 46, RightTriggerTouch = 1UL << 47,
    LeftStickTouch = 1UL << 48, RightStickTouch = 1UL << 49,
    LeftSystem = 1UL << 50, RightSystem = 1UL << 51,
    LeftSystemTouch = 1UL << 52, RightSystemTouch = 1UL << 53
}

// Shared by the OpenXR runtime and the offline layout editor. Enum names are saved layout keys.
internal static class VrControls
{
    internal const string Frame = "/interaction_profiles/valve/frame_controller_valve";
    internal const string Touch = "/interaction_profiles/oculus/touch_controller";
    internal const string Simple = "/interaction_profiles/khr/simple_controller";
    internal readonly record struct FrameButton(VrControl Control, string Path, string Label);
    internal static readonly FrameButton[] FrameButtons =
    [
        new(VrControl.LeftDpadUp, "dpad_up/click", "D-pad Up"),
        new(VrControl.LeftDpadDown, "dpad_down/click", "D-pad Down"),
        new(VrControl.LeftDpadLeft, "dpad_left/click", "D-pad Left"),
        new(VrControl.LeftDpadRight, "dpad_right/click", "D-pad Right"),
        new(VrControl.LeftSqueezeClick, "squeeze/click", "Left Grip Click"),
        new(VrControl.RightSqueezeClick, "squeeze/click", "Right Grip Click"),
        new(VrControl.LeftTriggerClick, "trigger/click", "Left Trigger Click"),
        new(VrControl.RightTriggerClick, "trigger/click", "Right Trigger Click"),
        new(VrControl.LeftDpadUpTouch, "dpad_up/touch", "D-pad Up Touch"),
        new(VrControl.LeftDpadDownTouch, "dpad_down/touch", "D-pad Down Touch"),
        new(VrControl.LeftDpadLeftTouch, "dpad_left/touch", "D-pad Left Touch"),
        new(VrControl.LeftDpadRightTouch, "dpad_right/touch", "D-pad Right Touch"),
        new(VrControl.RightATouch, "a/touch", "Right A Touch"),
        new(VrControl.RightBTouch, "b/touch", "Right B Touch"),
        new(VrControl.RightXTouch, "x/touch", "Right X Touch"),
        new(VrControl.RightYTouch, "y/touch", "Right Y Touch"),
        new(VrControl.LeftMenuTouch, "view/touch", "Left View Touch"),
        new(VrControl.RightMenuTouch, "menu/touch", "Right Menu Touch"),
        new(VrControl.LeftBumperTouch, "bumper/touch", "Left Bumper Touch"),
        new(VrControl.RightBumperTouch, "bumper/touch", "Right Bumper Touch"),
        new(VrControl.LeftSqueezeTouch, "squeeze/touch", "Left Grip Touch"),
        new(VrControl.RightSqueezeTouch, "squeeze/touch", "Right Grip Touch"),
        new(VrControl.LeftTriggerTouch, "trigger/touch", "Left Trigger Touch"),
        new(VrControl.RightTriggerTouch, "trigger/touch", "Right Trigger Touch"),
        new(VrControl.LeftStickTouch, "thumbstick/touch", "Left Stick Touch"),
        new(VrControl.RightStickTouch, "thumbstick/touch", "Right Stick Touch"),
        new(VrControl.LeftSystem, "system/click", "Left System"),
        new(VrControl.RightSystem, "system/click", "Right System"),
        new(VrControl.LeftSystemTouch, "system/touch", "Left System Touch"),
        new(VrControl.RightSystemTouch, "system/touch", "Right System Touch")
    ];
    private static readonly VrControl FrameMask = FrameButtons.Aggregate(VrControl.None, (mask, b) => mask | b.Control);
    internal static readonly VrControl TouchSignals = FrameButtons.Where(b => b.Path.EndsWith("/touch", StringComparison.Ordinal))
        .Aggregate(VrControl.None, (mask, b) => mask | b.Control);
    internal static readonly VrControl Left = VrControl.LeftStick | VrControl.LeftTrigger | VrControl.LeftSelect |
        VrControl.LeftBumper | VrControl.LeftX | VrControl.LeftY |
        VrControl.LeftMenu | VrControl.LeftSqueeze | VrControl.LeftStickClick |
        FrameButtons.Where(b => b.Control.ToString().StartsWith("Left", StringComparison.Ordinal))
            .Aggregate(VrControl.None, (mask, b) => mask | b.Control);
    internal const VrControl Sticks = VrControl.LeftStick | VrControl.RightStick;
    private const VrControl Common = Sticks | VrControl.LeftTrigger | VrControl.RightTrigger |
        VrControl.RightA | VrControl.RightB | VrControl.LeftStickClick | VrControl.RightStickClick;

    internal static readonly string[] Profiles = [Frame, Touch, Simple];
    internal static readonly VrControl[] Choices = Enum.GetValues<VrControl>().Where(c => c != VrControl.None).ToArray();
    // Role names belong to layouts, never to the physical OpenXR input mask.
    internal static readonly VrControl[] All = Choices.Where(c => !c.IsRole()).ToArray();
    internal static bool IsRole(this VrControl control) => control is VrControl.PrimaryTrigger or VrControl.SecondaryTrigger
        or VrControl.MovementStickClick or VrControl.TurningStickClick;

    internal static VrControl Supported(string profile) => profile switch
    {
        Frame => Common | VrControl.RightX | VrControl.RightY | VrControl.LeftBumper | VrControl.RightBumper |
            VrControl.LeftMenu | VrControl.RightMenu | VrControl.LeftSqueeze | VrControl.RightSqueeze | FrameMask,
        Touch => Common | VrControl.LeftX | VrControl.LeftY | VrControl.LeftMenu |
            VrControl.LeftSqueeze | VrControl.RightSqueeze,
        Simple => VrControl.LeftSelect | VrControl.RightSelect | VrControl.LeftMenu | VrControl.RightMenu,
        _ => VrControl.None
    };

    internal static string Name(string profile) => profile switch
    {
        Frame => "Steam Frame",
        Touch => "Touch",
        Simple => "Simple Controller",
        _ => profile.Replace("/interaction_profiles/", "").Replace('_', ' ')
    };

    internal static bool IsLeft(this VrControl control) => (control & Left) != 0;
    internal static bool IsStick(this VrControl control) => (control & Sticks) != 0;
    internal static string Glyph(this VrControl control) => control switch
    {
        VrControl.RightA => "A", VrControl.RightB => "B",
        VrControl.LeftX or VrControl.RightX => "X", VrControl.LeftY or VrControl.RightY => "Y",
        _ => ""
    };
    internal static string Label(this VrControl control) => control switch
    {
        VrControl.LeftSqueeze => "Left Grip Pressure",
        VrControl.RightSqueeze => "Right Grip Pressure",
        _ when (FrameMask & control) != 0 => Array.Find(FrameButtons, b => b.Control == control).Label,
        _ => control.ToString()
        .Replace("PrimaryTrigger", "Primary Trigger").Replace("SecondaryTrigger", "Secondary Trigger")
        .Replace("MovementStick", "Movement Stick").Replace("TurningStick", "Turning Stick")
        .Replace("Left", "Left ").Replace("Right", "Right ").Replace("StickClick", "Stick Click")
    };
}
