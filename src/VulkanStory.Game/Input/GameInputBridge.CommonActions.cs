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
        internal bool? PointerButton(string id)
        {
            var state = buttons.GetValueOrDefault(id);
            return state.Phase == ActionPhase.Cancelled || state.Value == null ? null : state.Active;
        }
        internal float? Scroll => sticks.GetValueOrDefault("Scroll") is { Phase: not ActionPhase.Cancelled } state
            ? state.Value?.Y : null;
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
                var axis = stick.GetValueOrDefault();
                float magnitude = axis.LengthSquared();
                var next = command.Id == "Scroll"
                    ? sticks.GetValueOrDefault(command.Id).Next(stick, reset, MathF.Abs(axis.Y) >= .5f, MathF.Abs(axis.Y) <= .25f)
                    : sticks.GetValueOrDefault(command.Id).Next(stick, reset, magnitude >= .2f * .2f, magnitude <= .15f * .15f);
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
    private bool previousGameplay;
    private (XrRuntime.TrackingFrame Previous, VrLayouts? Layouts)? pendingActions;

    internal void FinishTracking()
    {
        // Some loading frames bypass the stock screen hook entirely.
        if (pendingActions == null) return;
        ResolveActions(null);
        EndMenuPointer();
    }

    // SDL and stock dialogs can change ownership after the XR wait. Resolve only
    // once the current panel is known, before any stock pointer callbacks.
    internal void ResolveActions(MenuTarget? target, bool gameplay = false)
    {
        if (pendingActions is not { } pending) return;
        pendingActions = null;
        bool targetChanged = previousActionTarget != target || previousGameplay != gameplay ||
            target != null && menuTarget != target;
        previousActionTarget = target;
        previousGameplay = gameplay;
        var sources = ReadSources(pending.Previous, Tracking, pending.Layouts, targetChanged);
        foreach (var (command, source) in sources)
        {
            bool inContext = command.Context == VrCommands.UiContext ? target != null : gameplay;
            Actions.Observe(command, inContext, source.Binding != null, source.Reset,
                source.Value, source.Stick);
        }
    }
}
