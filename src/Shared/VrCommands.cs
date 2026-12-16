namespace VulkanStory.Settings;

internal sealed record VrCommand(string Id, string Label, bool Stick = false, string Context = "Gameplay")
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
            "Jump" => VrControl.RightA,
            "Sneak" => VrControl.RightB,
            "Sprint" => (supported & VrControl.RightX) != 0 ? VrControl.RightX : VrControl.LeftX,
            "Inventory" => (supported & VrControl.RightY) != 0 ? VrControl.RightY : VrControl.LeftY,
            _ => VrControl.None
        };
        return (supported & source) != 0 ? new VrBinding(source.ToString()) : null;
    }
}

internal static class VrCommands
{
    internal static readonly VrCommand Movement = new("Movement", "Movement", true);
    internal static readonly VrCommand Turning = new("Turning", "Turning", true);
    internal static readonly VrCommand PrimaryWorld = new("PrimaryWorld", "Primary world action");
    internal static readonly VrCommand SecondaryWorld = new("SecondaryWorld", "Secondary world action");
    internal static readonly VrCommand Jump = new("Jump", "Jump");
    internal static readonly VrCommand Sneak = new("Sneak", "Sneak");
    internal static readonly VrCommand Sprint = new("Sprint", "Sprint");
    internal static readonly VrCommand Inventory = new("Inventory", "Inventory");
    internal static readonly VrCommand[] All =
        [Movement, Turning, PrimaryWorld, SecondaryWorld, Jump, Sneak, Sprint, Inventory];
}
