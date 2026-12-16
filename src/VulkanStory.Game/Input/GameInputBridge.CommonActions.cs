using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal enum ActionPhase { Unbound, WaitingForRelease, Idle, Pressed, Held, Released, Cancelled }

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

    internal readonly record struct CommonActions(
        TrackedAction<Vector2> Movement, TrackedAction<Vector2> Turning,
        TrackedAction<float> PrimaryWorld, TrackedAction<float> SecondaryWorld,
        TrackedAction<bool> Jump, TrackedAction<bool> Sneak, TrackedAction<bool> Sprint, TrackedAction<bool> Inventory);

    internal CommonActions Actions { get; private set; }

    private void ObserveCommonActions(XrRuntime.TrackingFrame previous, XrRuntime.TrackingFrame frame, VrLayouts? layouts)
    {
        var sources = ReadSources(previous, frame, layouts);
        Actions = new(
            Stick(Actions.Movement, sources[VrCommands.Movement]),
            Stick(Actions.Turning, sources[VrCommands.Turning]),
            Trigger(Actions.PrimaryWorld, sources[VrCommands.PrimaryWorld]),
            Trigger(Actions.SecondaryWorld, sources[VrCommands.SecondaryWorld]),
            Button(Actions.Jump, sources[VrCommands.Jump]),
            Button(Actions.Sneak, sources[VrCommands.Sneak]),
            Button(Actions.Sprint, sources[VrCommands.Sprint]),
            Button(Actions.Inventory, sources[VrCommands.Inventory]));

        static TrackedAction<bool> Button(TrackedAction<bool> action, ActionSource source)
        {
            float? value = source.Value;
            bool down = value >= .6f || (action.Active && value > .4f);
            return action.Next(value == null ? null : down, source.Reset, down, value <= .4f);
        }

        static TrackedAction<float> Trigger(TrackedAction<float> action, ActionSource source) =>
            action.Next(source.Value, source.Reset, source.Value >= .6f, source.Value <= .4f);

        static TrackedAction<Vector2> Stick(TrackedAction<Vector2> action, ActionSource source)
        {
            var value = source.Stick;
            float magnitude = value.GetValueOrDefault().LengthSquared();
            return action.Next(value, source.Reset, magnitude >= .2f * .2f, magnitude <= .15f * .15f);
        }
    }
}
