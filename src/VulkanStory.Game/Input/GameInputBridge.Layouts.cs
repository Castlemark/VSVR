using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    private sealed class InputResolver
    {
        private readonly record struct Binding(VrCommand Command, VrControl Source, VrControl Modifier);
        private readonly List<Binding> active = [];
        private readonly Binding[] previous = new Binding[VrCommands.All.Length];
        private readonly bool[] reset = new bool[VrCommands.All.Length];
        private readonly List<(VrCommand Command, ActionPhase Reason)> cancelled = [];
        private readonly TrackedAction<float>[] physical = new TrackedAction<float>[VrControls.All.Length];
        private readonly bool[] latched = new bool[VrCommands.All.Length];
        private VrLayouts? layouts;
        private MenuTarget? target;
        private bool gameplay, initialized;
        private XrRuntime.TrackingFrame last;

        internal VrDevice Device { get; private set; }
        internal CommonActions Actions { get; } = new();
        internal VrControl Pressed { get; private set; }

        private static int Slot(VrControl control) => BitOperations.TrailingZeroCount((uint)control);

        internal void Resolve(XrRuntime.TrackingFrame frame, VrLayouts? settings, MenuTarget? owner,
            bool playing, bool captureChanged)
        {
            bool interrupted = !initialized || captureChanged || owner != target || playing != gameplay ||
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
            var profile = right.Profile ?? left.Profile;
            var device = new VrDevice(profile, available, left.Profile != profile ? left.Profile : null,
                frame.RightPrimaryHand, (left.Scroll != null ? VrControl.LeftStick : 0) |
                (right.Scroll != null ? VrControl.RightStick : 0));
            foreach (var item in cancelled) Actions.Disable(item.Command, item.Reason);
            cancelled.Clear();
            if (interrupted || device != Device || settings != layouts || leftChanged || rightChanged)
            {
                Device = device;
                layouts = settings;
                target = owner;
                gameplay = playing;
                Compile(interrupted, leftChanged, rightChanged);
            }
            initialized = true;
            last = frame;

            // Chords come first. Multiple held modifiers for one button are ambiguous: suppress
            // that press rather than choosing a command by catalogue order.
            VrControl claimed = 0;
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
                    var button = physical[Slot(source)];
                    if (modifier == 0) value = (claimed & source) != 0 ? null : button.Value;
                    else
                    {
                        var held = physical[Slot(modifier)];
                        if (reset[i] || !held.Active || !button.Active) latched[i] = false;
                        if (!reset[i] && button.Phase == ActionPhase.Pressed && held.Active)
                        {
                            claimed |= source;
                            if (held.Phase == ActionPhase.Pressed) claimed |= modifier;
                            latched[i] = !Ambiguous(binding);
                        }

                        value = button.Value == null || held.Value == null ? null : latched[i] ? button.Value : 0f;
                    }
                }
                Actions.Sample(command, reset[i], value, axis);
                reset[i] = false;
            }
        }

        private bool Ambiguous(Binding candidate)
        {
            foreach (var other in active)
            {
                if (other.Modifier == 0) break;
                if (other == candidate || !physical[Slot(other.Modifier)].Active) continue;
                if (other.Source == candidate.Source || other.Source == candidate.Modifier &&
                    physical[Slot(other.Source)].Phase == ActionPhase.Pressed) return true;
            }
            return false;
        }

        private void Compile(bool interrupted, bool leftChanged, bool rightChanged)
        {
            active.Clear();
            foreach (var command in VrCommands.All)
            {
                int i = command.Index;
                var saved = VrLayouts.Resolve(layouts, Device, command);
                var source = saved?.Source ?? VrControl.None;
                if (saved is not { } binding || !(command.Ui ? target != null : gameplay) ||
                    !command.Accepts(source) || !binding.Available(Device.ForSource(source).ForCommand(command)))
                {
                    var reason = saved == null ? ActionPhase.Unbound :
                        !(command.Ui ? target != null : gameplay) ? ActionPhase.InactiveContext : ActionPhase.Unavailable;
                    if (command.Stick ? Actions.Axis(command).Active : Actions[command].Active)
                        cancelled.Add((command, reason));
                    Actions.Disable(command, reason);
                    previous[i] = default;
                    continue;
                }
                var entry = new Binding(command, source, binding.ModifierSource);
                reset[i] = interrupted || previous[i] != entry || Changed(source) || Changed(entry.Modifier);
                previous[i] = entry;
                if (entry.Modifier == 0) active.Add(entry);
                else active.Insert(0, entry);
            }
            bool Changed(VrControl key) => key != 0 && (key.IsLeft() ? leftChanged : rightChanged);
        }

        private static float? ReadButton(XrRuntime.HandTracking hand, VrControl control) => control switch
        {
            VrControl.LeftTrigger or VrControl.RightTrigger => hand.Trigger,
            VrControl.LeftSelect or VrControl.RightSelect => Digital(hand.Select),
            VrControl.LeftBumper or VrControl.RightBumper => Digital(hand.Bumper),
            VrControl.RightA => Digital(hand.A), VrControl.RightB => Digital(hand.B),
            VrControl.LeftX or VrControl.RightX => Digital(hand.X),
            VrControl.LeftY or VrControl.RightY => Digital(hand.Y),
            _ => throw new ArgumentOutOfRangeException(nameof(control))
        };

        private static float? Digital(bool? pressed) => pressed == null ? null : pressed.Value ? 1f : 0f;
    }
}
