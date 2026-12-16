using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal VrDevice LayoutDevice { get; private set; }
    private VrLayouts? previousLayouts;
    private readonly record struct ActionSource(VrBinding? Binding, VrControl Control, bool Reset,
        float? Value, Vector2? Stick, VrControl Modifier, TrackedAction<float> ButtonState,
        TrackedAction<float> ModifierState, bool Combined);
    private readonly Dictionary<VrCommand, ActionSource> actionSources = new();
    private readonly HashSet<(string Context, VrControl Control)> claimedButtons = new();

    private Dictionary<VrCommand, ActionSource> ReadSources(XrRuntime.TrackingFrame previous,
        XrRuntime.TrackingFrame frame, VrLayouts? layouts, bool targetChanged)
    {
        var left = frame.Left;
        var right = frame.Right;
        string? profile = right.Profile ?? left.Profile;
        var available = VrControl.None;
        Include(VrControl.LeftStick, left.Stick != null);
        Include(VrControl.RightStick, right.Stick != null);
        Include(VrControl.LeftTrigger, left.Trigger != null);
        Include(VrControl.RightTrigger, right.Trigger != null);
        Include(VrControl.LeftSelect, left.Select != null);
        Include(VrControl.RightSelect, right.Select != null);
        Include(VrControl.LeftBumper, left.Bumper != null);
        Include(VrControl.RightBumper, right.Bumper != null);
        Include(VrControl.RightA, right.A != null);
        Include(VrControl.RightB, right.B != null);
        Include(VrControl.RightX, right.X != null);
        Include(VrControl.RightY, right.Y != null);
        Include(VrControl.LeftX, left.X != null);
        Include(VrControl.LeftY, left.Y != null);
        var scrollAxes = (left.Scroll != null ? VrControl.LeftStick : VrControl.None) |
            (right.Scroll != null ? VrControl.RightStick : VrControl.None);
        var device = new VrDevice(profile, available, left.Profile != profile ? left.Profile : null,
            frame.RightPrimaryHand, scrollAxes);
        bool refresh = LayoutDevice != device || previousLayouts != layouts;
        bool reset = previous.SessionGeneration != frame.SessionGeneration || previous.LocalSpace != frame.LocalSpace ||
            previous.InputRevision != frame.InputRevision || targetChanged;
        LayoutDevice = device;
        previousLayouts = layouts;

        if (!frame.Focused || left.Profile == null) left = default;
        if (!frame.Focused || right.Profile == null) right = default;
        claimedButtons.Clear();
        foreach (var command in VrCommands.All)
        {
            if (!actionSources.TryGetValue(command, out var old)) refresh = true;
            var binding = refresh ? VrLayouts.Resolve(layouts, device, command) : old.Binding;
            var control = refresh ? binding?.Source ?? VrControl.None : old.Control;
            var modifier = refresh ? binding?.ModifierSource ?? VrControl.None : old.Modifier;
            if (refresh && binding is { } assigned && (!command.Accepts(control) ||
                !assigned.Available(device.ForSource(control).ForCommand(command))))
                control = VrControl.None;
            bool changed = reset || control != old.Control || binding != old.Binding ||
                ProfileChanged(control) || ProfileChanged(modifier);
            float? value = ReadButton(control);
            Vector2? stick = control == VrControl.LeftStick ? left.Stick :
                control == VrControl.RightStick ? right.Stick : null;
            if (command.Id == "Scroll" && stick == null &&
                (control == VrControl.LeftStick ? left.Scroll : control == VrControl.RightStick ? right.Scroll : null) is { } y)
                stick = new Vector2(0, y);
            TrackedAction<float> buttonState = default, modifierState = default;
            bool combined = false;
            if (modifier != VrControl.None)
            {
                buttonState = Advance(old.ButtonState, value, changed);
                modifierState = Advance(old.ModifierState, ReadButton(modifier), changed);
                // Only the button's down edge can start a combination, including two edges in one sample.
                combined = old.Combined && buttonState.Active && modifierState.Active;
                if (buttonState.Phase == ActionPhase.Pressed && modifierState.Active &&
                    claimedButtons.Add((command.Context, control)))
                {
                    combined = true;
                    if (modifierState.Phase == ActionPhase.Pressed) claimedButtons.Add((command.Context, modifier));
                }
                if (value == null || modifierState.Value == null) value = null;
                else if (!combined) value = 0f;
            }
            actionSources[command] = new(binding, control, changed, value, stick, modifier,
                buttonState, modifierState, combined);
        }
        // Resolve all combinations before exposing plain presses, independent of command list order.
        // A missing sample disarms the plain action until its own button returns to neutral.
        if (claimedButtons.Count != 0)
        {
            foreach (var command in VrCommands.All)
            {
                var source = actionSources[command];
                if (source.Modifier == VrControl.None && claimedButtons.Contains((command.Context, source.Control)))
                    actionSources[command] = source with { Value = null };
            }
        }
        return actionSources;

        bool ProfileChanged(VrControl source) => source != VrControl.None && ((source & VrDevice.Left) != 0
            ? previous.Left.Profile != frame.Left.Profile : previous.Right.Profile != frame.Right.Profile);
        static TrackedAction<float> Advance(TrackedAction<float> old, float? value, bool changed) =>
            old.Next(value, changed, value >= .6f, value <= .4f);
        float? ReadButton(VrControl control) => control switch
        {
            VrControl.LeftTrigger => left.Trigger, VrControl.RightTrigger => right.Trigger,
            VrControl.LeftSelect => Digital(left.Select), VrControl.RightSelect => Digital(right.Select),
            VrControl.LeftBumper => Digital(left.Bumper), VrControl.RightBumper => Digital(right.Bumper),
            VrControl.RightA => Digital(right.A), VrControl.RightB => Digital(right.B),
            VrControl.LeftX => Digital(left.X), VrControl.LeftY => Digital(left.Y),
            VrControl.RightX => Digital(right.X), VrControl.RightY => Digital(right.Y),
            _ => null
        };

        void Include(VrControl control, bool present) { if (present) available |= control; }
        static float? Digital(bool? pressed) => pressed == null ? null : pressed.Value ? 1f : 0f;
    }
}
