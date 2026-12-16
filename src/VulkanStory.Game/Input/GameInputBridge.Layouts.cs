using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal VrDevice LayoutDevice { get; private set; }
    private VrLayouts? previousLayouts;
    private readonly record struct ActionSource(VrBinding? Binding, VrControl Control, bool Reset,
        float? Value, Vector2? Stick);
    private readonly Dictionary<VrCommand, ActionSource> actionSources = new();

    private Dictionary<VrCommand, ActionSource> ReadSources(XrRuntime.TrackingFrame previous,
        XrRuntime.TrackingFrame frame, VrLayouts? layouts)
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
        var device = new VrDevice(profile, available, left.Profile != profile ? left.Profile : null);
        bool refresh = LayoutDevice != device || previousLayouts != layouts;
        bool reset = previous.SessionGeneration != frame.SessionGeneration || previous.LocalSpace != frame.LocalSpace ||
            previous.InputRevision != frame.InputRevision;
        LayoutDevice = device;
        previousLayouts = layouts;

        if (!Tracked(left)) left = default;
        if (!Tracked(right)) right = default;
        // Keep the raw click available to the pointer, but never to a remapped action while it owns input.
        if (menuTarget != null)
        {
            if (frame.RightPrimaryHand) right = right with { Trigger = null, Select = null };
            else left = left with { Trigger = null, Select = null };
        }
        foreach (var command in VrCommands.All)
        {
            if (!actionSources.TryGetValue(command, out var old)) refresh = true;
            var binding = refresh ? VrLayouts.Resolve(layouts, device, command) : old.Binding;
            var control = refresh ? binding?.Source ?? VrControl.None : old.Control;
            if (!command.Accepts(control)) control = VrControl.None;
            bool leftSide = (control & VrDevice.Left) != 0;
            bool changed = reset || binding != old.Binding || (leftSide
                ? previous.Left.Profile != frame.Left.Profile : previous.Right.Profile != frame.Right.Profile);
            float? value = control switch
            {
                VrControl.LeftTrigger => left.Trigger, VrControl.RightTrigger => right.Trigger,
                VrControl.LeftSelect => Digital(left.Select), VrControl.RightSelect => Digital(right.Select),
                VrControl.LeftBumper => Digital(left.Bumper), VrControl.RightBumper => Digital(right.Bumper),
                VrControl.RightA => Digital(right.A), VrControl.RightB => Digital(right.B),
                VrControl.LeftX => Digital(left.X), VrControl.LeftY => Digital(left.Y),
                VrControl.RightX => Digital(right.X), VrControl.RightY => Digital(right.Y),
                _ => null
            };
            Vector2? stick = control == VrControl.LeftStick ? left.Stick :
                control == VrControl.RightStick ? right.Stick : null;
            actionSources[command] = new(binding, control, changed, value, stick);
        }
        return actionSources;

        void Include(VrControl control, bool present) { if (present) available |= control; }
        bool Tracked(XrRuntime.HandTracking hand) => frame.Focused && hand.Profile != null &&
            (hand.Aim.FullyTracked != null || hand.Grip.FullyTracked != null);
        static float? Digital(bool? pressed) => pressed == null ? null : pressed.Value ? 1f : 0f;
    }
}
