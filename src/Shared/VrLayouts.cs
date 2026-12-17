namespace VulkanStory.Settings;

internal readonly record struct VrDevice(string? LeftProfile, string? RightProfile, VrControl Available,
    bool RightPrimaryHand = false, VrControl ScrollAxes = VrControl.None)
{
    internal string? Profile => RightProfile ?? LeftProfile;
    internal bool Has(string profile) => profile == LeftProfile || profile == RightProfile;

    // The editor limits choices to one profile, but a change can also affect the other hand.
    private sealed record Pair(VrDevice Device);
    private Pair? LivePair { get; init; }
    internal VrDevice Combined => LivePair == null ? this : LivePair.Device with { RightPrimaryHand = RightPrimaryHand };

    internal VrDevice ForProfile(string profile)
    {
        if (LeftProfile == RightProfile) return this;
        var side = profile == LeftProfile ? VrControls.Left : ~VrControls.Left;
        return this with { LeftProfile = profile, RightProfile = profile, Available = Available & side,
            ScrollAxes = ScrollAxes & side, LivePair = LeftProfile != null && RightProfile != null ? new(this) : null };
    }

    internal VrDevice ForCommand(VrCommand command)
    {
        if (!command.Ui) return this;
        return this with { Available = (Available | (command == VrCommands.Scroll ? ScrollAxes : 0)) & ~Reserved };
    }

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
    private enum Precedence { Unavailable, Default, SavedRole, SavedControl }

    private readonly VrDevice device;
    private readonly VrControl supported;
    private readonly VrBinding?[] assignments = new VrBinding?[VrCommands.All.Length];
    private readonly VrBinding?[] resolved = new VrBinding?[VrCommands.All.Length];
    private readonly Dictionary<(bool Ui, VrBinding Binding), (int Index, Precedence Priority)> winners = new();

    internal VrResolvedLayout(VrLayouts? layouts, VrDevice device)
    {
        this.device = device;
        if (device.Profile == null) return;
        var mixed = device.LeftProfile != null && device.RightProfile != null && device.LeftProfile != device.RightProfile;
        supported = mixed ? (Support(device.LeftProfile!) & VrControls.Left) | (Support(device.RightProfile!) & ~VrControls.Left)
            : Support(device.Profile);
        var right = layouts?.GetValueOrDefault(device.Profile);
        var left = mixed ? layouts?.GetValueOrDefault(device.LeftProfile!) : null;
        // Both hands must agree on the winning axes before resolving any role or modifier.
        ResolveGroup(true);
        ResolveGroup(false);

        VrControl Support(string profile)
        {
            var mask = VrControls.Supported(profile);
            return mask != 0 ? mask : device.Available;
        }

        void ResolveGroup(bool axes)
        {
            foreach (var command in VrCommands.All)
            {
                if (command.Stick != axes) continue;
                var (assignment, priority) = Select(command);
                assignments[command.Index] = assignment;
                if (assignment is not { } binding) continue;
                var physical = Physical(binding);
                if (physical.Source == 0 || physical.Modifier != null &&
                    (physical.ModifierSource == 0 || physical.ModifierSource == physical.Source)) continue;
                // Retain physical mappings for display, but never displace a working command.
                if (!Usable(command, physical)) priority = Precedence.Unavailable;
                var key = (command.Ui, physical);
                if (winners.TryGetValue(key, out var winner))
                {
                    if (winner.Priority >= priority) continue;
                    resolved[winner.Index] = null;
                }
                winners[key] = (command.Index, priority);
                resolved[command.Index] = physical;
            }
        }

        (VrBinding? Binding, Precedence Priority) Select(VrCommand command)
        {
            VrBinding? rightBinding = null, leftBinding = null;
            bool hasRight = right?.TryGetValue(command.Id, out rightBinding) == true;
            if (!mixed) return hasRight ? (rightBinding, Rank(rightBinding)) : (Default(command), Precedence.Default);
            bool hasLeft = left?.TryGetValue(command.Id, out leftBinding) == true;
            // A profile supplies its own hand's controls. Prefer usable overrides, then
            // fixed over relative bindings, retaining right-hand preference for ties.
            if (rightBinding is { } savedRight && Physical(savedRight).Source.IsLeft()) rightBinding = null;
            if (leftBinding is { } savedLeft && !Physical(savedLeft).Source.IsLeft()) leftBinding = null;
            bool usableLeft = leftBinding is { } leftChoice && Usable(command, Physical(leftChoice));
            bool usableRight = rightBinding is { } rightChoice && Usable(command, Physical(rightChoice));
            bool preferLeft = usableLeft != usableRight ? usableLeft : Rank(leftBinding) > Rank(rightBinding);
            var custom = preferLeft ? leftBinding : rightBinding;
            if (usableLeft || usableRight) return (custom, Rank(custom));

            var standard = Default(command);
            if (standard is { } primary && !Usable(command, Physical(primary)) &&
                command.Alternate != 0 && !hasLeft && !hasRight &&
                Usable(command, new VrBinding(command.Alternate.ToString())))
                return (new VrBinding(command.Alternate.ToString()), Precedence.Default);
            if (standard is { } value && !(Physical(value).Source.IsLeft() ? hasLeft : hasRight) &&
                (custom == null || Usable(command, Physical(value)))) return (value, Precedence.Default);
            return (custom, Rank(custom));
        }

        static Precedence Rank(VrBinding? binding) => binding is not { } value ? Precedence.Default :
            value.Source.IsRole() || value.ModifierSource.IsRole() ? Precedence.SavedRole : Precedence.SavedControl;
    }

    internal VrBinding? Assignment(VrCommand command) => assignments[command.Index];
    internal VrBinding? Resolve(VrCommand command) => resolved[command.Index];
    internal bool Usable(VrCommand command, VrBinding physical) => command.Accepts(physical.Source) &&
        physical.Available(device.ForCommand(command));

    internal VrCommand? MenuOverride(VrCommand command) => Shadow(command)?.Menu;

    internal VrMenuShadow? Shadow(VrCommand command)
    {
        if (!command.InWorldShortcut || Resolve(command) is not { } binding || !Usable(command, binding)) return null;
        if (((binding.Source | binding.ModifierSource) & device.Reserved) != 0)
            return new(command, VrCommands.PrimaryClick, true);
        if (winners.TryGetValue((true, binding), out var ui) && ui.Priority != Precedence.Unavailable)
            return new(command, VrCommands.All[ui.Index], false);
        return null;
    }

    internal string? Status(VrCommand command)
    {
        if (!command.Supported) return "Unavailable in VR";
        if (Assignment(command) is not { } assigned) return "Unbound";
        var physical = Physical(assigned);
        if (command.Ui && ((physical.Source | physical.ModifierSource) & device.Reserved) != 0)
            return "Reserved for pointing";
        if (!Usable(command, physical)) return "Unavailable on this controller";
        if (Resolve(command) == null) return "Conflict";
        return null;
    }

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
        if (command == VrCommands.Sprint)
        {
            if ((device.Available & Physical(command.Standard)) != 0) return new VrBinding(command.Standard.ToString());
            return (device.Available & VrControl.RightX) != 0 ? new VrBinding(nameof(VrControl.RightX)) :
                (device.Available & VrControl.LeftX) != 0 ? new VrBinding(nameof(VrControl.LeftX)) : null;
        }
        var controls = command.Ui ? supported | device.ForCommand(command).Available : supported;
        var source = (controls & Physical(command.Standard)) != 0 ? command.Standard : command.Alternate;
        return (controls & Physical(source)) != 0 ? new VrBinding(source.ToString()) : null;
    }
}

internal readonly record struct VrMenuShadow(VrCommand Shortcut, VrCommand Menu, bool Pointing);

internal sealed class VrBindingChange(VrCommand[] conflicts, VrCommand[] affected, string? issue,
    Action<VrLayouts>? apply = null, VrMenuShadow[]? shadows = null)
{
    internal VrCommand[] Conflicts { get; } = conflicts;
    internal VrCommand[] Affected { get; } = affected;
    internal string? Issue { get; } = issue;
    internal VrMenuShadow[] Shadows { get; } = shadows ?? [];
    internal bool RequiresConfirmation => Conflicts.Length != 0 || Affected.Length != 0 || Shadows.Length != 0;
    internal bool SameImpact(VrBindingChange other) => Issue == other.Issue &&
        Conflicts.SequenceEqual(other.Conflicts) && Affected.SequenceEqual(other.Affected) && Shadows.SequenceEqual(other.Shadows);

    internal void ApplyTo(VrLayouts layouts)
    {
        if (apply == null) throw new ArgumentException(Issue);
        apply(layouts);
    }
}

// Absence inherits the profile default. An explicit null suppresses it even after reload.
internal sealed class VrLayouts : Dictionary<string, Dictionary<string, VrBinding?>>
{
    internal VrBindingChange Preview(VrDevice device, VrCommand command, VrBinding? binding, bool restore = false)
    {
        if (device.Profile is not { } profile) return new([], [], "Choose a controller type.");
        if (!command.Supported) return new([], [], "Unavailable in VR.");
        var before = new VrResolvedLayout(this, device);
        if (restore) binding = before.Default(command);
        else if (binding is { } value)
        {
            var physical = before.Physical(value);
            if (physical.Source != 0 && physical.Source == physical.ModifierSource)
                return new([], [], "Choose a different modifier.");
            if (!before.Usable(command, physical))
                return new([], [], "That control is unavailable. Choose another control.");
        }

        // Replace only direct matches. Secondary losses remain assigned and can recover
        // when an axis, hand or conflicting binding changes again.
        var target = binding is { } candidate ? before.Physical(candidate) : (VrBinding?)null;
        VrCommand[] conflicts = target != null ? VrCommands.All.Where(other =>
            other != command && other.Supported && other.Ui == command.Ui && before.Assignment(other) is { } assigned &&
            before.Physical(assigned) == target).ToArray() : [];
        var original = this.GetValueOrDefault(profile);
        var snapshot = new Dictionary<string, VrBinding?>(original ?? new());
        var edited = new Dictionary<string, VrBinding?>(snapshot);
        foreach (var other in conflicts) edited[other.Id] = null;
        if (restore) edited.Remove(command.Id);
        else edited[command.Id] = binding;

        var simulated = new VrLayouts();
        foreach (var pair in this) simulated.Add(pair.Key, pair.Value);
        simulated[profile] = edited;
        var after = new VrResolvedLayout(simulated, device);
        if (target != null && after.Resolve(command) != target)
            return new([], [], "This assignment is blocked by another binding.");

        var combined = device.Combined;
        var partner = combined.LeftProfile == profile ? combined.RightProfile : combined.LeftProfile;
        var partnerSnapshot = partner != null && partner != profile && this.GetValueOrDefault(partner) is { } savedPartner
            ? new Dictionary<string, VrBinding?>(savedPartner) : null;
        var liveBefore = combined == device ? before : new VrResolvedLayout(this, combined);
        var liveAfter = combined == device ? after : new VrResolvedLayout(simulated, combined);
        if (!restore && binding is { } selected && liveAfter != after &&
            (liveAfter.Assignment(command) != selected || liveAfter.Resolve(command) is not { } active ||
                !liveAfter.Usable(command, active)))
            return new([], [], "The other controller layout blocks this assignment. Review its bindings first.");
        var affected = VrCommands.All.Where(other => other.Supported && other != command && !conflicts.Contains(other) &&
            (Lost(other, before, after) || liveBefore != before && Lost(other, liveBefore, liveAfter))).ToArray();
        var shadows = new List<VrMenuShadow>();
        foreach (var shortcut in VrCommands.Shortcuts)
            if (liveAfter.Shadow(shortcut) is { } shadow &&
                (liveBefore.Shadow(shortcut) != shadow || liveBefore.Resolve(shortcut) != liveAfter.Resolve(shortcut)))
                shadows.Add(shadow);
        return new(conflicts, affected, null, layouts =>
        {
            if (layouts != this || !Unchanged(profile, snapshot) ||
                partner != null && partner != profile && !Unchanged(partner, partnerSnapshot))
                throw new ArgumentException("Controller layout changed. Review the binding again.");
            layouts[profile] = edited;
        }, shadows.ToArray());

        bool Unchanged(string key, Dictionary<string, VrBinding?>? expected)
        {
            var current = this.GetValueOrDefault(key);
            return (current?.Count ?? 0) == (expected?.Count ?? 0) && (expected == null ||
                expected.All(pair => current != null && current.TryGetValue(pair.Key, out var saved) && saved == pair.Value));
        }

        static bool Lost(VrCommand other, VrResolvedLayout from, VrResolvedLayout to) =>
            from.Resolve(other) is { } previous && (to.Resolve(other) is not { } next ||
                from.Usable(other, previous) && !to.Usable(other, next) ||
                from.Assignment(other) != to.Assignment(other));
    }

    internal void Apply(VrBindingChange change) => change.ApplyTo(this);
}
