using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    private sealed class SprintState
    {
        internal bool Down { get; private set; }

        internal void Update(CommonActions actions, VrControl source, bool reset)
        {
            if (!VrCommands.Sprint.TogglesWhileMoving(source))
            {
                Down = actions.Sprint.Active;
                return;
            }
            if (reset || !actions.Movement.Active) Down = false;
            else if (actions.Sprint.Phase == ActionPhase.Pressed) Down = !Down;
        }
    }

    private sealed class InputResolver
    {
        private readonly record struct Binding(VrCommand Command, VrControl Source, VrControl Modifier);
        private readonly List<Binding> active = [];
        private readonly Binding[] previous = new Binding[VrCommands.All.Length];
        private readonly bool[] reset = new bool[VrCommands.All.Length];
        private readonly List<(VrCommand Command, ActionPhase Reason)> cancelled = [];
        // Indexed by bit position; role-only flags leave gaps in the physical mask.
        private const int Slots = sizeof(ulong) * 8;
        private readonly TrackedAction<float>[] physical = new TrackedAction<float>[Slots];
        private readonly VrControl[] modifiers = new VrControl[Slots];
        private readonly VrControl[] owners = new VrControl[Slots];
        private readonly SprintState sprint = new();
        private VrControl suppressed;
        private VrLayouts? layouts;
        private Ownership ownership;
        private bool initialized;
        private XrRuntime.TrackingFrame last;

        internal VrDevice Device { get; private set; }
        internal ActionBuffer Actions { get; } = new();
        internal VrControl Pressed { get; private set; }
        // Only invalidates key sequences emitted by DispatchTravel, not every layout refresh.
        internal bool BindingsChanged { get; private set; }
        internal VrControl MovementSource => previous[VrCommands.Movement.Index].Source;
        internal bool SprintDown => sprint.Down;
        internal void Interrupt() => initialized = false;

        private static int Slot(VrControl control) => BitOperations.TrailingZeroCount((ulong)control);

        internal void Resolve(XrRuntime.TrackingFrame frame, VrLayouts? settings, Ownership owner)
        {
            bool interrupted = !initialized || owner != ownership ||
                last.SessionGeneration != frame.SessionGeneration || last.LocalSpace != frame.LocalSpace ||
                last.InputRevision != frame.InputRevision || last.Focused != frame.Focused;
            var left = frame.Focused ? frame.Left : default;
            var right = frame.Focused ? frame.Right : default;
            bool leftChanged = last.Left.Profile != left.Profile, rightChanged = last.Right.Profile != right.Profile;
            var available = VrControl.None;
            Pressed = VrControl.None;
            foreach (var control in VrControls.All)
            {
                bool onLeft = control.IsLeft();
                var hand = onLeft ? left : right;
                if (control.IsStick())
                {
                    if (hand.Profile != null && hand.Stick is { } stick)
                    {
                        available |= control;
                        if (stick.LengthSquared() >= .36f) Pressed |= control;
                    }
                    else if (hand.Profile != null && Math.Abs(hand.Scroll.GetValueOrDefault()) >= .6f)
                        Pressed |= control;
                    continue;
                }
                float? value = hand.Profile == null ? null : ReadButton(hand, control);
                if (value != null) available |= control;
                ref var state = ref physical[Slot(control)];
                state = Button(state, value, interrupted || (onLeft ? leftChanged : rightChanged));
                if (state.Active) Pressed |= control;
            }
            var device = new VrDevice(left.Profile, right.Profile, available,
                frame.RightPrimaryHand, (left.Scroll != null ? VrControl.LeftStick : 0) |
                (right.Scroll != null ? VrControl.RightStick : 0));
            foreach (var item in cancelled) Actions.Disable(item.Command, item.Reason);
            cancelled.Clear();
            BindingsChanged = interrupted;
            bool resetSprint = interrupted;
            if (interrupted || device != Device || settings != layouts)
            {
                Device = device;
                layouts = settings;
                ownership = owner;
                Compile(new VrResolvedLayout(settings, device), interrupted, leftChanged, rightChanged);
                resetSprint |= reset[VrCommands.Movement.Index] || reset[VrCommands.Sprint.Index];
                BindingsChanged |= resetSprint || reset[VrCommands.Jump.Index] || reset[VrCommands.Sneak.Index];
            }
            initialized = true;
            last = frame;

            ResolvePresses();
            foreach (var binding in active)
            {
                var (command, source, modifier) = binding;
                int i = command.Index;
                float? value = null;
                Vector2? axis = null;
                if (source.IsStick())
                {
                    var hand = source.IsLeft() ? left : right;
                    axis = hand.Stick;
                    if (axis == null && command == VrCommands.Scroll && hand.Scroll is { } y)
                        axis = new Vector2(0, y);
                }
                else
                {
                    int slot = Slot(source);
                    var button = physical[slot];
                    value = button.Value == null ? null :
                        owners[slot] == modifier && (suppressed & source) == 0 ? button.Value : 0f;
                }
                Actions.Sample(command, reset[i], value, axis);
                reset[i] = false;
            }

            sprint.Update(Actions.Current, previous[VrCommands.Sprint.Index].Source, resetSprint);
        }

        private void ResolvePresses()
        {
            // A source has one owner until release. A released modifier cannot promote a plain press.
            suppressed &= Pressed;
            VrControl fresh = 0;
            foreach (var source in VrControls.All)
            {
                if (source.IsStick()) continue;
                int slot = Slot(source);
                if (!physical[slot].Active) owners[slot] = 0;
                else if (physical[slot].Phase == ActionPhase.Pressed)
                    fresh |= source;
                else if (owners[slot] != 0 && (owners[slot] & modifiers[slot] & Pressed) == 0)
                    suppressed |= source;
            }
            for (var remaining = fresh; remaining != 0; remaining &= (VrControl)((ulong)remaining - 1))
            {
                int slot = Slot(remaining);
                var matches = modifiers[slot] & Pressed;
                suppressed |= matches & fresh;
                if (BitOperations.PopCount((ulong)matches) > 1) suppressed |= (VrControl)(1UL << slot);
                owners[slot] = matches;
            }
        }

        private void Compile(VrResolvedLayout layout, bool interrupted, bool leftChanged, bool rightChanged)
        {
            active.Clear();
            Array.Clear(modifiers);
            var toggle = ownership.DialogToggle;
            foreach (var command in VrCommands.All)
            {
                int i = command.Index;
                var saved = layout.Resolve(command);
                var source = saved?.Source ?? VrControl.None;
                bool enabled = ownership.Context == (command.Ui ? InputContext.Menu : InputContext.Gameplay);
                // Only the foreground dialog keeps its shortcut. Menu clicks take precedence.
                if (command == toggle && saved is { } shortcut)
                    enabled = ((source | shortcut.ModifierSource) & Device.Reserved) == 0 &&
                        !VrCommands.All.Any(ui => ui.Ui && layout.Resolve(ui) == shortcut);
                if (saved is not { } binding || !enabled ||
                    !command.Accepts(source) || !binding.Available(Device.ForSource(source).ForCommand(command)))
                {
                    var reason = saved == null ? ActionPhase.Unbound :
                        !enabled ? ActionPhase.InactiveContext : ActionPhase.Unavailable;
                    if (command.Stick ? Actions.Current.Axis(command).Active : Actions.Current[command].Active)
                        cancelled.Add((command, reason));
                    Actions.Disable(command, reason);
                    reset[i] = previous[i] != default;
                    previous[i] = default;
                    continue;
                }
                var entry = new Binding(command, source, binding.ModifierSource);
                reset[i] = interrupted || previous[i] != entry || Changed(source) || Changed(entry.Modifier);
                previous[i] = entry;
                modifiers[Slot(source)] |= entry.Modifier;
                active.Add(entry);
            }
            bool Changed(VrControl key) => key != 0 && (key.IsLeft() ? leftChanged : rightChanged);
        }

        private static float? ReadButton(XrRuntime.HandTracking hand, VrControl control) => control switch
        {
            VrControl.LeftTrigger or VrControl.RightTrigger => hand.Trigger,
            VrControl.LeftSelect or VrControl.RightSelect => Digital(hand.Select),
            VrControl.LeftMenu or VrControl.RightMenu => Digital(hand.Menu),
            VrControl.LeftSqueeze or VrControl.RightSqueeze => hand.Squeeze,
            VrControl.LeftStickClick or VrControl.RightStickClick => Digital(hand.StickClick),
            VrControl.LeftBumper or VrControl.RightBumper => Digital(hand.Bumper),
            VrControl.RightA => Digital(hand.A), VrControl.RightB => Digital(hand.B),
            VrControl.LeftX or VrControl.RightX => Digital(hand.X),
            VrControl.LeftY or VrControl.RightY => Digital(hand.Y),
            _ => (hand.ExtraAvailable & (ulong)control) == 0 ? null : Digital((hand.ExtraPressed & (ulong)control) != 0)
        };

        private static float? Digital(bool? pressed) => pressed == null ? null : pressed.Value ? 1f : 0f;
    }
}
