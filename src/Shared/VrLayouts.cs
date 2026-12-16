namespace VulkanStory.Settings;

internal readonly record struct VrDevice(string? LeftProfile, string? RightProfile, VrControl Available,
    bool RightPrimaryHand = false, VrControl ScrollAxes = VrControl.None)
{
    internal string? Profile => RightProfile ?? LeftProfile;
    internal bool Has(string profile) => profile == LeftProfile || profile == RightProfile;

    internal VrDevice ForProfile(string profile)
    {
        if (LeftProfile == RightProfile) return this;
        var side = profile == LeftProfile ? VrControls.Left : ~VrControls.Left;
        return new(profile, profile, Available & side, RightPrimaryHand, ScrollAxes & side);
    }

    internal VrDevice ForCommand(VrCommand command)
    {
        if (!command.Ui) return this;
        return this with { Available = (Available | (command == VrCommands.Scroll ? ScrollAxes : 0)) & ~Reserved };
    }

    internal VrDevice ForSource(VrControl source) =>
        (source.IsLeft() ? LeftProfile : RightProfile) is { } profile ? ForProfile(profile) : default;

    internal VrControl Reserved => RightPrimaryHand ? VrControl.RightTrigger | VrControl.RightSelect :
        VrControl.LeftTrigger | VrControl.LeftSelect;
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

    internal string Label => Modifier == null ? Source.Label() : $"{ModifierSource.Label()} + {Source.Label()}";
}

// Absence inherits the profile default. An explicit null suppresses it even after reload.
internal sealed class VrLayouts : Dictionary<string, Dictionary<string, VrBinding?>>
{
    internal static VrBinding? Resolve(VrLayouts? layouts, VrDevice device, VrCommand command)
    {
        if (device.Profile == null) return null;
        if (device.LeftProfile is { } left && device.RightProfile != null && left != device.RightProfile)
        {
            var rightDevice = device.ForProfile(device.Profile);
            var leftDevice = device.ForProfile(left);
            var right = Resolve(layouts, rightDevice, command);
            var other = Resolve(layouts, leftDevice, command);
            if (right is { } r && r.Available(rightDevice.ForCommand(command))) return r;
            if (other is { } l && l.Available(leftDevice.ForCommand(command))) return l;
            if (right is { } savedRight && !savedRight.Source.IsLeft()) return savedRight;
            return other is { } savedLeft && savedLeft.Source.IsLeft() ? savedLeft : null;
        }
        if (layouts?.GetValueOrDefault(device.Profile)?.TryGetValue(command.Id, out var saved) == true)
            return saved;
        return command.Default(device);
    }

    internal VrCommand[] Conflicts(VrDevice device, VrCommand command, VrBinding? binding) =>
        binding == null ? [] : VrCommands.All.Where(other => other != command &&
            other.Context == command.Context && Resolve(this, device, other) == binding).ToArray();

    internal void Assign(VrDevice device, VrCommand command, VrBinding? binding, bool replace, bool restore = false)
    {
        if (device.Profile == null) throw new ArgumentException("Choose a controller type.");
        if (restore) binding = command.Default(device);
        else if (binding is { } value && (!command.Accepts(value.Source) || !value.Available(device.ForCommand(command))))
            throw new ArgumentException("That control is unavailable. Choose another control.");
        var conflicts = Conflicts(device, command, binding);
        if (conflicts.Length != 0 && !replace) throw new ArgumentException("Confirm replacement first.");
        if (!TryGetValue(device.Profile, out var layout) || layout == null)
            this[device.Profile] = layout = new();
        foreach (var other in conflicts) layout[other.Id] = null;
        if (restore) layout.Remove(command.Id);
        else layout[command.Id] = binding;
    }
}
