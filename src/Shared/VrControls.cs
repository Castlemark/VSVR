namespace VulkanStory.Settings;

[Flags]
internal enum VrControl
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
    LeftStickClick = 262144, RightStickClick = 524288
}

// Shared by the OpenXR runtime and the offline layout editor. Enum names are saved layout keys.
internal static class VrControls
{
    internal const string Frame = "/interaction_profiles/valve/frame_controller_valve";
    internal const string Touch = "/interaction_profiles/oculus/touch_controller";
    internal const string Simple = "/interaction_profiles/khr/simple_controller";
    internal const VrControl Left = VrControl.LeftStick | VrControl.LeftTrigger | VrControl.LeftSelect |
        VrControl.LeftBumper | VrControl.LeftX | VrControl.LeftY |
        VrControl.LeftMenu | VrControl.LeftSqueeze | VrControl.LeftStickClick;
    internal const VrControl Sticks = VrControl.LeftStick | VrControl.RightStick;
    private const VrControl Common = Sticks | VrControl.LeftTrigger | VrControl.RightTrigger |
        VrControl.RightA | VrControl.RightB;

    internal static readonly string[] Profiles = [Frame, Touch, Simple];
    internal static readonly VrControl[] All = Enum.GetValues<VrControl>().Where(c => c != VrControl.None).ToArray();

    internal static VrControl Supported(string profile) => profile switch
    {
        Frame => Common | VrControl.RightX | VrControl.RightY | VrControl.LeftBumper | VrControl.RightBumper,
        Touch => Common | VrControl.LeftX | VrControl.LeftY | VrControl.LeftMenu |
            VrControl.LeftSqueeze | VrControl.RightSqueeze | VrControl.LeftStickClick | VrControl.RightStickClick,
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
    internal static string Label(this VrControl control) => control.ToString()
        .Replace("Left", "Left ").Replace("Right", "Right ").Replace("StickClick", "Stick Click");
}
