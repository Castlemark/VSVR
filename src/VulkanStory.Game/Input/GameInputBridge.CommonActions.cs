using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal enum ActionPhase { Unbound, Unavailable, InactiveContext, WaitingForRelease, Idle, Pressed, Held, Released, Cancelled }

    internal readonly record struct TrackedAction<T>(ActionPhase Phase, T? Value) where T : struct
    {
        internal bool Active => Phase is ActionPhase.Pressed or ActionPhase.Held;

        internal TrackedAction<T> Next(T? value, bool interrupted, bool pressed, bool neutral)
        {
            if (Active && (value == null || interrupted))
                return new(ActionPhase.Cancelled, neutral ? value : null);
            if (value == null) return default;

            // A newly available source must be observed at rest before it can activate.
            if (interrupted || Value == null)
                return neutral ? new(ActionPhase.Idle, value) : new(ActionPhase.WaitingForRelease, null);
            if (Active) return new(neutral ? ActionPhase.Released : ActionPhase.Held, value);
            return new(pressed ? ActionPhase.Pressed : ActionPhase.Idle, value);
        }
    }

    internal sealed class CommonActions
    {
        private readonly Dictionary<string, TrackedAction<Vector2>> sticks = new();
        private readonly Dictionary<string, TrackedAction<float>> buttons = new();

        internal IReadOnlyDictionary<string, TrackedAction<Vector2>> Sticks => sticks;
        internal IReadOnlyDictionary<string, TrackedAction<float>> Buttons => buttons;
        internal TrackedAction<Vector2> Movement => sticks.GetValueOrDefault(VrCommands.Movement.Id);
        internal TrackedAction<Vector2> Turning => sticks.GetValueOrDefault(VrCommands.Turning.Id);
        internal TrackedAction<float> PrimaryWorld => buttons.GetValueOrDefault(VrCommands.PrimaryWorld.Id);
        internal TrackedAction<float> SecondaryWorld => buttons.GetValueOrDefault(VrCommands.SecondaryWorld.Id);
        internal TrackedAction<bool> Jump => Digital(VrCommands.Jump);
        internal TrackedAction<bool> Sneak => Digital(VrCommands.Sneak);
        internal TrackedAction<bool> Sprint => Digital(VrCommands.Sprint);
        internal TrackedAction<bool> Inventory => Digital(VrCommands.Inventory);

        private TrackedAction<bool> Digital(VrCommand command)
        {
            var action = buttons.GetValueOrDefault(command.Id);
            return new(action.Phase, action.Value == null ? null : action.Active);
        }

        internal void Observe(VrCommand command, bool inContext, bool bound, bool reset,
            float? value, Vector2? stick)
        {
            var missing = !bound ? ActionPhase.Unbound :
                !inContext ? ActionPhase.InactiveContext : ActionPhase.Unavailable;
            if (command.Stick)
            {
                if (!inContext) stick = null;
                float magnitude = stick.GetValueOrDefault().LengthSquared();
                var next = sticks.GetValueOrDefault(command.Id).Next(stick, reset,
                    magnitude >= .2f * .2f, magnitude <= .15f * .15f);
                sticks[command.Id] = next.Phase == ActionPhase.Unbound ? new(missing, null) : next;
            }
            else
            {
                if (!inContext) value = null;
                var next = buttons.GetValueOrDefault(command.Id).Next(value, reset, value >= .6f, value <= .4f);
                buttons[command.Id] = next.Phase == ActionPhase.Unbound ? new(missing, null) : next;
            }
        }

    }

    internal CommonActions Actions { get; } = new();
    private MenuTarget? previousActionTarget;

    private void ObserveCommonActions(XrRuntime.TrackingFrame previous, XrRuntime.TrackingFrame frame, VrLayouts? layouts)
    {
        var sources = ReadSources(previous, frame, layouts);
        bool targetChanged = previousActionTarget != menuTarget;
        previousActionTarget = menuTarget;
        foreach (var (command, source) in sources)
        {
            bool inContext = (command.Context == VrCommands.UiContext) == (menuTarget != null);
            Actions.Observe(command, inContext, source.Binding != null, source.Reset || targetChanged,
                source.Value, source.Stick);
        }
    }
}
