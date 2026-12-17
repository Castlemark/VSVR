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

    internal bool Available(VrDevice device)
    {
        var source = Source;
        var modifier = ModifierSource;
        return (device.Available & source) != 0 &&
            (Modifier == null || (IsButton(source) && IsButton(modifier) && source != modifier &&
                (device.Available & modifier) != 0));
    }

    internal string Label => Modifier == null ? Source.Label() : $"{ModifierSource.Label()} + {Source.Label()}";
}

internal sealed class VrResolvedLayout
{
    private readonly VrDevice device;
    private readonly VrBinding?[] assignments = new VrBinding?[VrCommands.All.Length];
    private readonly VrBinding?[] resolved = new VrBinding?[VrCommands.All.Length];

    internal VrResolvedLayout(VrLayouts? layouts, VrDevice device)
    {
        this.device = device;
        if (device.Profile == null) return;
        if (device.LeftProfile is { } left && device.RightProfile is { } right && left != right)
        {
            Merge(new(layouts, device.ForProfile(left)), new(layouts, device.ForProfile(right)), layouts);
            return;
        }
        var saved = layouts?.GetValueOrDefault(device.Profile);
        var winners = new Dictionary<(string Context, VrBinding Binding), (int Index, int Priority)>();
        // Resolve axes first: click roles follow the winning stick, not a displaced default.
        ResolveGroup(true);
        ResolveGroup(false);

        void ResolveGroup(bool axes)
        {
            foreach (var command in VrCommands.All)
            {
                if (command.Stick != axes) continue;
                VrBinding? assignment = null;
                bool custom = saved?.TryGetValue(command.Id, out assignment) == true;
                if (!custom) assignment = Default(command);
                assignments[command.Index] = assignment;
                if (assignment is not { } binding) continue;
                var physical = Physical(binding);
                // Fixed overrides beat roles, roles beat defaults. Ties retain catalog order.
                int priority = !custom ? 0 : binding == physical ? 2 : 1;
                var key = (command.Context, physical);
                if (winners.TryGetValue(key, out var winner))
                {
                    if (winner.Priority >= priority) continue;
                    resolved[winner.Index] = null;
                }
                winners[key] = (command.Index, priority);
                resolved[command.Index] = physical;
            }
        }
    }

    private void Merge(VrResolvedLayout left, VrResolvedLayout right, VrLayouts? layouts)
    {
        foreach (var command in VrCommands.All)
        {
            var r = right.Resolve(command);
            var l = left.Resolve(command);
            // Prefer a usable binding; retain an offline one only on its own side.
            var selected = r is { } rb && rb.Available(right.device.ForCommand(command)) ? right :
                l is { } lb && lb.Available(left.device.ForCommand(command)) ? left :
                r is { } rs && !rs.Source.IsLeft() ? right :
                l is { } ls && ls.Source.IsLeft() ? left : null;
            // The other hand's default X fallback must not displace the movement click.
            if (command == VrCommands.Sprint && left.Assignment(command)?.Source == VrControl.MovementStickClick &&
                l is { } click && click.Available(left.device) &&
                layouts?.GetValueOrDefault(right.device.Profile!)?.ContainsKey(command.Id) != true)
                selected = left;
            assignments[command.Index] = selected?.Assignment(command);
            resolved[command.Index] = selected?.Resolve(command);
        }
    }

    internal VrBinding? Assignment(VrCommand command) => assignments[command.Index];
    internal VrBinding? Resolve(VrCommand command) => resolved[command.Index];

    private VrControl StickClick(VrCommand axis) => Resolve(axis)?.Source switch
    {
        VrControl.LeftStick => VrControl.LeftStickClick,
        VrControl.RightStick => VrControl.RightStickClick,
        _ => VrControl.None
    };

    internal VrControl Physical(VrControl control) => control switch
    {
        VrControl.PrimaryTrigger => device.RightPrimaryHand ? VrControl.RightTrigger : VrControl.LeftTrigger,
        VrControl.SecondaryTrigger => device.RightPrimaryHand ? VrControl.LeftTrigger : VrControl.RightTrigger,
        VrControl.MovementStickClick => StickClick(VrCommands.Movement),
        VrControl.TurningStickClick => StickClick(VrCommands.Turning),
        _ => control
    };

    internal VrBinding Physical(VrBinding binding) => new(
        binding.Source.IsRole() ? Physical(binding.Source).ToString() : binding.Control,
        binding.ModifierSource.IsRole() ? Physical(binding.ModifierSource).ToString() : binding.Modifier);

    internal VrBinding? Default(VrCommand command)
    {
        var supported = VrControls.Supported(device.Profile ?? "");
        if (supported == VrControl.None) supported = device.Available;
        if (command == VrCommands.Sprint)
        {
            if ((device.Available & Physical(command.Standard)) != 0) return new VrBinding(command.Standard.ToString());
            return (device.Available & VrControl.RightX) != 0 ? new VrBinding(nameof(VrControl.RightX)) :
                (device.Available & VrControl.LeftX) != 0 ? new VrBinding(nameof(VrControl.LeftX)) : null;
        }
        if (command.Ui) supported |= device.ForCommand(command).Available;
        var source = (supported & Physical(command.Standard)) != 0 ? command.Standard : command.Alternate;
        return (supported & Physical(source)) != 0 ? new VrBinding(source.ToString()) : null;
    }

    internal VrCommand[] Conflicts(VrCommand command, VrBinding? binding)
    {
        if (binding == null) return [];
        var candidate = Physical(binding.Value);
        return VrCommands.All.Where(other => other != command && other.Context == command.Context &&
            Assignment(other) is { } assigned && Physical(assigned) == candidate).ToArray();
    }
}

// Absence inherits the profile default. An explicit null suppresses it even after reload.
internal sealed class VrLayouts : Dictionary<string, Dictionary<string, VrBinding?>>
{
    internal VrCommand[] Conflicts(VrDevice device, VrCommand command, VrBinding? binding) =>
        new VrResolvedLayout(this, device).Conflicts(command, binding);

    internal void Assign(VrDevice device, VrCommand command, VrBinding? binding, bool replace, bool restore = false)
    {
        if (device.Profile == null) throw new ArgumentException("Choose a controller type.");
        var current = new VrResolvedLayout(this, device);
        if (restore) binding = current.Default(command);
        else if (binding is { } value && (!command.Accepts(value.Source) || !current.Physical(value).Available(device.ForCommand(command))))
            throw new ArgumentException("That control is unavailable. Choose another control.");
        var conflicts = current.Conflicts(command, binding);
        if (conflicts.Length != 0 && !replace) throw new ArgumentException("Confirm replacement first.");
        if (!TryGetValue(device.Profile, out var layout) || layout == null)
            this[device.Profile] = layout = new();
        foreach (var other in conflicts) layout[other.Id] = null;
        if (restore) layout.Remove(command.Id);
        else layout[command.Id] = binding;
    }
}
