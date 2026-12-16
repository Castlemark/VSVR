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

        internal TrackedAction<T> Next(T? value, bool reset, bool pressed, bool neutral,
            ActionPhase missing = ActionPhase.Unavailable)
        {
            if (Active && (value == null || reset))
                return new(ActionPhase.Cancelled, neutral ? value : null);
            if (value == null) return new(missing, null);
            if (reset || Value == null)
                return neutral ? new(ActionPhase.Idle, value) : new(ActionPhase.WaitingForRelease, null);
            if (Active) return new(neutral ? ActionPhase.Released : ActionPhase.Held, value);
            return new(pressed ? ActionPhase.Pressed : ActionPhase.Idle, value);
        }
    }

    private static TrackedAction<float> Button(TrackedAction<float> state, float? value, bool reset = false) =>
        state.Next(value, reset, value >= .6f, value <= .4f);

    internal sealed class CommonActions
    {
        private readonly TrackedAction<float>[] buttons = new TrackedAction<float>[VrCommands.All.Length];
        private readonly TrackedAction<Vector2>[] sticks = new TrackedAction<Vector2>[VrCommands.All.Length];
        internal TrackedAction<float> this[VrCommand command] => buttons[command.Index];
        internal TrackedAction<Vector2> Axis(VrCommand command) => sticks[command.Index];
        internal TrackedAction<Vector2> Movement => Axis(VrCommands.Movement);
        internal TrackedAction<Vector2> Turning => Axis(VrCommands.Turning);
        internal TrackedAction<float> PrimaryWorld => this[VrCommands.PrimaryWorld];
        internal TrackedAction<float> SecondaryWorld => this[VrCommands.SecondaryWorld];
        internal TrackedAction<float> Jump => this[VrCommands.Jump];
        internal TrackedAction<float> Sneak => this[VrCommands.Sneak];
        internal TrackedAction<float> Sprint => this[VrCommands.Sprint];
        internal TrackedAction<float> Inventory => this[VrCommands.Inventory];

        internal void Disable(VrCommand command, ActionPhase reason)
        {
            int i = command.Index;
            if (command.Stick) sticks[i] = sticks[i].Next(null, true, false, false, reason);
            else buttons[i] = buttons[i].Next(null, true, false, false, reason);
        }

        internal void Sample(VrCommand command, bool reset, float? value, Vector2? axis)
        {
            int i = command.Index;
            if (!command.Stick) buttons[i] = Button(buttons[i], value, reset);
            else
            {
                var stick = axis.GetValueOrDefault();
                bool scroll = command == VrCommands.Scroll;
                float magnitude = scroll ? Math.Abs(stick.Y) : stick.LengthSquared();
                sticks[i] = sticks[i].Next(axis, reset, magnitude >= (scroll ? .5f : .2f * .2f),
                    magnitude <= (scroll ? .25f : .15f * .15f));
            }
        }
    }

    internal CommonActions Actions => resolver.Actions;
    internal VrDevice LayoutDevice => resolver.Device;
    private bool captureRequested;
    internal bool CapturingBinding { get; private set; }
    internal VrControl PollBinding()
    {
        // Lease one frame. Closing the settings host cannot leave input captured.
        captureRequested = true;
        return resolver.Pressed;
    }
    private readonly InputResolver resolver = new();
    private bool awaitingContext;
    private VrLayouts? currentLayouts;

    // The stock GUI determines ownership after the XR wait. No screen callback means a loading frame.
    internal void FinishTracking()
    {
        if (!awaitingContext) return;
        ResolveActions(null);
        EndMenuPointer();
    }

    internal void ResolveActions(MenuTarget? target, bool gameplay = false)
    {
        if (!awaitingContext) return;
        awaitingContext = false;
        CapturingBinding = captureRequested && target != null;
        captureRequested = false;
        resolver.Resolve(Tracking, currentLayouts, target, gameplay, menuTarget != target);
    }
}
