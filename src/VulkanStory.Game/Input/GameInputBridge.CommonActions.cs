using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal enum ActionPhase { Unbound, WaitingForRelease, Idle, Pressed, Held, Released, Cancelled }

    internal readonly record struct TrackedAction<T>(ActionPhase Phase, T? Value) where T : struct
    {
        private bool Active => Phase is ActionPhase.Pressed or ActionPhase.Held;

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

    private void ObserveCommonActions(XrRuntime.TrackingFrame previous, XrRuntime.TrackingFrame frame, bool pointerOnRight)
    {
        bool reset = previous.SessionGeneration != frame.SessionGeneration || previous.LocalSpace != frame.LocalSpace ||
            previous.InputRevision != frame.InputRevision;
        var left = Available(frame.Left);
        var right = Available(frame.Right);
        bool resetLeft = reset || previous.Left.Profile != left.Profile;
        bool resetRight = reset || previous.Right.Profile != right.Profile;

        // Frame has all four face buttons on the right; Touch splits them across hands.
        bool xyRight = frame.Right.Profile == OpenXrRuntime.FrameControllerProfile;
        var xy = xyRight ? right : left;
        bool resetXY = (xyRight ? resetRight : resetLeft) ||
            xyRight != (previous.Right.Profile == OpenXrRuntime.FrameControllerProfile);
        bool reserveClick = menuTarget != null;
        Actions = new(
            Stick(Actions.Movement, left.Stick, resetLeft),
            Stick(Actions.Turning, right.Stick, resetRight),
            Trigger(Actions.PrimaryWorld, reserveClick && pointerOnRight ? null : right.Trigger, resetRight),
            Trigger(Actions.SecondaryWorld, reserveClick && !pointerOnRight ? null : left.Trigger, resetLeft),
            Button(Actions.Jump, right.A, resetRight),
            Button(Actions.Sneak, right.B, resetRight),
            Button(Actions.Sprint, xy.X, resetXY),
            Button(Actions.Inventory, xy.Y, resetXY));

        XrRuntime.HandTracking Available(XrRuntime.HandTracking hand) =>
            frame.Focused && hand.Profile != null && (hand.Aim.FullyTracked != null || hand.Grip.FullyTracked != null)
                ? hand : default;

        static TrackedAction<bool> Button(TrackedAction<bool> action, bool? value, bool reset) =>
            action.Next(value, reset, value == true, value == false);

        static TrackedAction<float> Trigger(TrackedAction<float> action, float? value, bool reset) =>
            action.Next(value, reset, value >= .6f, value <= .4f);

        static TrackedAction<Vector2> Stick(TrackedAction<Vector2> action, Vector2? value, bool reset)
        {
            float magnitude = value.GetValueOrDefault().LengthSquared();
            return action.Next(value, reset, magnitude >= .2f * .2f, magnitude <= .15f * .15f);
        }
    }
}
