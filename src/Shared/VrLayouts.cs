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
    RightX = 4096, RightY = 8192
}

internal readonly record struct VrDevice(string? Profile, VrControl Available, string? OtherProfile = null)
{
    internal const VrControl Left = VrControl.LeftStick | VrControl.LeftTrigger | VrControl.LeftSelect |
        VrControl.LeftBumper | VrControl.LeftX | VrControl.LeftY;

    internal VrDevice ForProfile(string profile) => OtherProfile == null ? this :
        new(profile, Available & (profile == OtherProfile ? Left : ~Left));

    internal const string Frame = "/interaction_profiles/valve/frame_controller_valve";
    internal const string Touch = "/interaction_profiles/oculus/touch_controller";
    internal const string Simple = "/interaction_profiles/khr/simple_controller";
    private const VrControl Common = VrControl.LeftStick | VrControl.RightStick |
        VrControl.LeftTrigger | VrControl.RightTrigger | VrControl.RightA | VrControl.RightB;

    internal static VrControl Supported(string profile) => profile switch
    {
        Frame => Common | VrControl.RightX | VrControl.RightY | VrControl.LeftBumper | VrControl.RightBumper,
        Touch => Common | VrControl.LeftX | VrControl.LeftY,
        Simple => VrControl.LeftSelect | VrControl.RightSelect,
        _ => VrControl.None
    };

    internal static string Name(string profile) => profile switch
    {
        Frame => "Steam Frame",
        Touch => "Touch",
        Simple => "Simple Controller",
        _ => profile.Replace("/interaction_profiles/", "").Replace('_', ' ')
    };
}

internal readonly record struct VrBinding(string Control, string? Modifier = null)
{
    private static VrControl Parse(string? name) => Enum.TryParse<VrControl>(name, out var value) && Enum.IsDefined(value)
        ? value : VrControl.None;

    internal VrControl Source => Parse(Control);
    internal VrControl ModifierSource => Parse(Modifier);
    internal static bool IsButton(VrControl control) =>
        control is not (VrControl.None or VrControl.LeftStick or VrControl.RightStick);

    internal bool Available(VrDevice device) => (device.Available & Source) != 0 &&
        (Modifier == null || (IsButton(Source) && IsButton(ModifierSource) && Source != ModifierSource &&
            (device.Available & ModifierSource) != 0));

    private static string Describe(string? name) => name?.Replace("Left", "Left ").Replace("Right", "Right ") ?? "Unknown";
    internal string Label => Modifier == null ? Describe(Control) : $"{Describe(Modifier)} + {Describe(Control)}";
}

// Absence inherits the profile default. An explicit null suppresses it even after reload.
internal sealed class VrLayouts : Dictionary<string, Dictionary<string, VrBinding?>>
{
    internal static VrBinding? Resolve(VrLayouts? layouts, VrDevice device, VrCommand command)
    {
        if (device.Profile == null) return null;
        if (device.OtherProfile is { } left)
        {
            var rightBinding = Resolve(layouts, device.ForProfile(device.Profile), command);
            if (rightBinding is { } right && (right.Source & ~VrDevice.Left) != 0) return right;
            var leftBinding = Resolve(layouts, device.ForProfile(left), command);
            return leftBinding is { } candidate && (candidate.Source & VrDevice.Left) != 0 ? candidate : null;
        }
        if (layouts?.GetValueOrDefault(device.Profile)?.TryGetValue(command.Id, out var saved) == true)
            return saved;
        return command.Default(device);
    }

    internal VrCommand[] Conflicts(VrDevice device, VrCommand command, VrBinding? binding) =>
        binding == null ? [] : VrCommands.All.Where(other => other.Id != command.Id &&
            other.Context == command.Context && Resolve(this, device, other) == binding).ToArray();

    internal void Assign(VrDevice device, VrCommand command, VrBinding? binding, bool replace)
    {
        if (device.Profile == null) throw new ArgumentException("Choose a controller type.");
        if (binding is { } value && (!command.Accepts(value.Source) || !value.Available(device)))
            throw new ArgumentException("That control is unavailable. Choose another control.");
        var conflicts = Conflicts(device, command, binding);
        if (conflicts.Length != 0 && !replace) throw new ArgumentException("Confirm replacement first.");
        if (!TryGetValue(device.Profile, out var layout) || layout == null)
            this[device.Profile] = layout = new();
        foreach (var other in conflicts) layout[other.Id] = null;
        layout[command.Id] = binding;
    }
}
