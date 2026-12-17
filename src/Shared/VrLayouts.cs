namespace VulkanStory.Settings;

internal readonly record struct VrDevice(string? LeftProfile, string? RightProfile, VrControl Available,
    bool RightPrimaryHand = false, VrControl ScrollAxes = VrControl.None)
{
    internal string? Profile => RightProfile ?? LeftProfile;
    internal bool Has(string profile) => profile == LeftProfile || profile == RightProfile;
    internal VrLayouts? Layouts { get; init; }

    private VrControl StickClick(VrCommand axis)
    {
        var stick = VrLayouts.Assignment(Layouts, this, axis)?.Source;
        return stick switch
        {
            VrControl.LeftStick => VrControl.LeftStickClick,
            VrControl.RightStick => VrControl.RightStickClick,
            _ => VrControl.None
        };
    }

    internal VrControl Physical(VrControl control) => control switch
    {
        VrControl.PrimaryTrigger => RightPrimaryHand ? VrControl.RightTrigger : VrControl.LeftTrigger,
        VrControl.SecondaryTrigger => RightPrimaryHand ? VrControl.LeftTrigger : VrControl.RightTrigger,
        VrControl.MovementStickClick => StickClick(VrCommands.Movement),
        VrControl.TurningStickClick => StickClick(VrCommands.Turning),
        _ => control
    };

    internal VrDevice ForProfile(string profile)
    {
        if (LeftProfile == RightProfile) return this;
        var side = profile == LeftProfile ? VrControls.Left : ~VrControls.Left;
        return this with { LeftProfile = profile, RightProfile = profile, Available = Available & side, ScrollAxes = ScrollAxes & side };
    }

    internal VrDevice ForCommand(VrCommand command)
    {
        if (!command.Ui) return this;
        return this with { Available = (Available | (command == VrCommands.Scroll ? ScrollAxes : 0)) & ~Reserved };
    }

    internal VrDevice ForSource(VrControl source) =>
        (source.IsLeft() ? LeftProfile : RightProfile) is { } profile ? ForProfile(profile) : default;

    internal VrControl Reserved => RightPrimaryHand ? VrControl.RightTrigger | VrControl.RightTriggerClick | VrControl.RightSelect :
        VrControl.LeftTrigger | VrControl.LeftTriggerClick | VrControl.LeftSelect;
}

internal readonly record struct VrBinding(string Control, string? Modifier = null)
{
    private static VrControl Parse(string? name) => Enum.TryParse<VrControl>(name, out var value) && Enum.IsDefined(value)
        ? value : VrControl.None;

    internal VrControl Source => Parse(Control);
    internal VrControl ModifierSource => Parse(Modifier);
    internal static bool IsButton(VrControl control) =>
        control is not (VrControl.None or VrControl.LeftStick or VrControl.RightStick);

    internal VrBinding Physical(VrDevice device) => new(
        Source.IsRole() ? device.Physical(Source).ToString() : Control,
        ModifierSource.IsRole() ? device.Physical(ModifierSource).ToString() : Modifier);

    internal bool Available(VrDevice device)
    {
        var source = device.Physical(Source);
        var modifier = device.Physical(ModifierSource);
        return (device.Available & source) != 0 &&
            (Modifier == null || (IsButton(source) && IsButton(modifier) && source != modifier &&
                (device.Available & modifier) != 0));
    }

    internal string Label => Modifier == null ? Source.Label() : $"{ModifierSource.Label()} + {Source.Label()}";
}

// Absence inherits the profile default. An explicit null suppresses it even after reload.
internal sealed class VrLayouts : Dictionary<string, Dictionary<string, VrBinding?>>
{
    internal static VrBinding? Assignment(VrLayouts? layouts, VrDevice device, VrCommand command) =>
        device.Profile != null && layouts?.GetValueOrDefault(device.Profile)?.TryGetValue(command.Id, out var saved) == true
            ? saved : command.Default(device with { Layouts = layouts });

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
        device = device with { Layouts = layouts };
        if (Assignment(layouts, device, command) is not { } binding) return null;
        var physical = binding.Physical(device);
        var layout = layouts?.GetValueOrDefault(device.Profile);
        if (layout == null) return physical;
        bool inherited = !layout.ContainsKey(command.Id);
        if (!inherited && physical == binding) return physical;
        // Hand or stick changes can bring a role onto a fixed assignment. Suppress it
        // without editing either assignment, so switching back restores it.
        foreach (var other in VrCommands.All)
        {
            if (other == command || other.Context != command.Context ||
                !layout.TryGetValue(other.Id, out var saved) || saved is not { } custom) continue;
            if (custom.Physical(device) == physical && (inherited || custom == physical || other.Index < command.Index))
                return null;
        }
        return physical;
    }

    internal VrCommand[] Conflicts(VrDevice device, VrCommand command, VrBinding? binding)
    {
        device = device with { Layouts = this };
        return binding == null ? [] : VrCommands.All.Where(other => other != command &&
            other.Context == command.Context && Assignment(this, device, other)?.Physical(device) == binding.Value.Physical(device)).ToArray();
    }

    internal void Assign(VrDevice device, VrCommand command, VrBinding? binding, bool replace, bool restore = false)
    {
        if (device.Profile == null) throw new ArgumentException("Choose a controller type.");
        device = device with { Layouts = this };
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
