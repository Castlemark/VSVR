using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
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

    internal readonly struct CommonActions(TrackedAction<float>[] buttons, TrackedAction<Vector2>[] sticks)
    {
        internal TrackedAction<float> this[VrCommand command] => buttons[command.Index];
        internal TrackedAction<Vector2> Axis(VrCommand command) => sticks[command.AxisIndex];
        internal TrackedAction<Vector2> Movement => Axis(VrCommands.Movement);
        internal TrackedAction<Vector2> Turning => Axis(VrCommands.Turning);
        internal TrackedAction<float> PrimaryWorld => this[VrCommands.PrimaryWorld];
        internal TrackedAction<float> SecondaryWorld => this[VrCommands.SecondaryWorld];
        internal TrackedAction<float> Jump => this[VrCommands.Jump];
        internal TrackedAction<float> Sneak => this[VrCommands.Sneak];
        internal TrackedAction<float> Sprint => this[VrCommands.Sprint];
        internal TrackedAction<float> Inventory => this[VrCommands.Inventory];
    }

    private sealed class ActionBuffer
    {
        private TrackedAction<float>[] buttons = new TrackedAction<float>[VrCommands.All.Length];
        private TrackedAction<Vector2>[] sticks = new TrackedAction<Vector2>[VrCommands.AxisCount];
        internal CommonActions Current => new(buttons, sticks);
        private bool sharedButtons, sharedSticks;

        internal CommonActions Publish()
        {
            sharedButtons = sharedSticks = true;
            return Current;
        }

        // Only the first change after publication needs a private copy.
        private static void Set<T>(ref TrackedAction<T>[] values, ref bool shared, int index,
            TrackedAction<T> next) where T : struct
        {
            if (values[index] == next) return;
            if (shared) values = [.. values];
            shared = false;
            values[index] = next;
        }

        internal void Disable(VrCommand command, ActionPhase reason)
        {
            if (command.Stick) Set(ref sticks, ref sharedSticks, command.AxisIndex,
                Current.Axis(command).Next(null, true, false, false, reason));
            else Set(ref buttons, ref sharedButtons, command.Index, Current[command].Next(null, true, false, false, reason));
        }

        internal void Sample(VrCommand command, bool reset, float? value, Vector2? axis)
        {
            if (!command.Stick) Set(ref buttons, ref sharedButtons, command.Index, Button(Current[command], value, reset));
            else
            {
                var stick = axis.GetValueOrDefault();
                bool scroll = command == VrCommands.Scroll;
                float magnitude = scroll ? Math.Abs(stick.Y) : stick.LengthSquared();
                Set(ref sticks, ref sharedSticks, command.AxisIndex,
                    Current.Axis(command).Next(axis, reset, magnitude >= (scroll ? .5f : .2f * .2f),
                        magnitude <= (scroll ? .25f : .15f * .15f)));
            }
        }
    }

    internal enum InputContext { Inactive, Gameplay, Menu, BindingCapture }
    internal readonly record struct Ownership(InputContext Context, object? Owner, object? Content = null,
        VrCommand? DialogToggle = null);
    private (GuiDialog? Dialog, VrCommand? Command) openedByController;
    internal readonly record struct InputFrame(Ownership Owner, XrRuntime.TrackingFrame Tracking,
        CommonActions Actions, VrDevice Device, object? Capture, VrControl Captured, PointerInput Pointer);
    internal InputFrame Frame { get; private set; }
    internal CommonActions Actions => Frame.Actions;
    private readonly InputResolver resolver = new();
    private GameGuiBindings? xrGui;

    // Desktop focus and mouse capture do not determine who owns OpenXR input.
    private static bool EligibleForGameplay(ClientMain client) =>
        !client.IsPaused && VrLocomotion.Active(client);

    // Stock callbacks can run after the player state changed within this frame.
    private ClientMain? GameplayClient => Frame.Owner is { Context: InputContext.Gameplay, Owner: ClientMain client }
        && EligibleForGameplay(client) ? client : null;

    internal bool OwnsGameplay(ClientMain client) => ReferenceEquals(GameplayClient, client);

    private Ownership CurrentOwner(XrRuntime.TrackingFrame tracking, bool capturing)
    {
        if (!tracking.Focused) return default;
        var gui = xrGui ??= new();
        if (gui.CurrentScreen is not { } screen || screen is GuiScreenLoadingGame) return default;
        var menu = capturing ? InputContext.BindingCapture : InputContext.Menu;
        if (screen is not GuiScreenRunningGame running) return new(menu, screen, screen.ElementComposer);
        if (gui.RunningGame(running) is not { api: not null } client) return default;
        if (openedByController.Dialog is { } prior && !prior.IsOpened()) openedByController = default;
        if (MenuGuiPointer.WorldTarget.InputOwner(client) is { } dialog)
        {
            if (capturing) return new(menu, client, dialog);
            // Some stock dialogs don't publish a toggle code. Only reuse the opener for that exact instance.
            var toggle = ReferenceEquals(dialog, openedByController.Dialog) ? openedByController.Command :
                VrCommands.DialogToggles.FirstOrDefault(command => command.Hotkey == dialog.ToggleKeyCombinationCode);
            return new(menu, client, dialog, toggle);
        }
        openedByController = default;
        return !capturing && tracking.CanLook && EligibleForGameplay(client) ? new(InputContext.Gameplay, client) : default;
    }

    internal void ResolveFrame(XrRuntime xr, RendererSettings settings, ClientMain? world,
        VrLocomotion.Orientation orientation, bool climbing)
    {
        var previous = Frame;
        ResolveFrame(xr.Tracking with { RightPrimaryHand = settings.VrRightPrimaryHand },
            xr.ShouldRender && xr.Tracking.Focused, settings.VrControllerLayouts, xr.FrameElapsedSeconds);
        bool crouching = Locomotion.BeginFrame(world, GameplayClient, xr, settings, orientation, Actions.Turning, climbing);
        Locomotion.UpdateFacing(previous, Frame, orientation.LocalToBody);
        if (xr.Tracking.CanLook && ToggleDialog())
        {
            StopTravel();
            return;
        }
        DispatchTravel(settings.VrPlayerFacing, crouching);
    }

    private bool ToggleDialog()
    {
        var client = GameplayClient;
        if (client == null && Frame.Owner.DialogToggle == null) return false;
        foreach (var command in VrCommands.DialogToggles)
        {
            if (Actions[command].Phase != ActionPhase.Pressed) continue;
            var key = HeldKey.Resolve(command.Hotkey!, (GlKeys)(-1));
            if (key.Code is < 0 or >= 240) continue;
            // Toggling changes input ownership, so release the key in this frame.
            try { InjectControllerKey(key.Event(), true); }
            finally { InjectControllerKey(key.Event(), false); }
            if (client != null) openedByController = (MenuGuiPointer.WorldTarget.InputOwner(client), command);
            return true;
        }
        return false;
    }

    internal void ResolveFrame(XrRuntime.TrackingFrame tracking, bool canPoint, VrLayouts? layouts, float? elapsed)
    {
        var capture = RuntimeControl.VrCapture.Read();
        var owner = CurrentOwner(tracking, capture != null);
        bool pointing = owner.Context is InputContext.Menu or InputContext.BindingCapture;
        if (!pointing || owner.Owner != Frame.Owner.Owner) EndMenuPointer(owner.Context == InputContext.Gameplay);
        else if (owner != Frame.Owner) CancelMenuPress();
        ObserveTracking(tracking, pointing && canPoint, elapsed);
        resolver.Resolve(tracking, layouts, owner);
        if (resolver.BindingsChanged) lastControllerRelease = null;
        var actions = resolver.Actions.Publish();
        if (owner.Context != InputContext.BindingCapture) capture = null;
        var pointer = new PointerInput(pointerAim, tracking.PrimaryHand.TriggerOrSelect,
            actions[VrCommands.PrimaryClick], actions[VrCommands.SecondaryClick], actions.Axis(VrCommands.Scroll));
        Frame = new(owner, tracking, actions, resolver.Device, capture, resolver.Pressed, pointer);
    }
}
