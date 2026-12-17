using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    // Detached composer and bridge: no events reach open dialogs, inventory or gameplay.
    internal bool CheckMenuPointerForHarness(ClientMain client)
    {
        if (!DialogWorkspaceHarness.Enabled) throw new InvalidOperationException();
        var input = new GameInputBridge(platform, bindings, notePhysicalInput, cursorPosition, wheelSensitivity);
        var probe = new PointerProbe(client.api);
        using var composer = client.api.Gui.CreateCompo("pointer-fixture", ElementBounds.Fixed(0, 0, 100, 100))
            .AddInteractiveElement(probe, "probe").Compose();
        var target = new MenuTarget(composer, composer);
        var aim = (Vector3.Zero, Quaternion.Identity);
        void Sample(ActionPhase middle, ActionPhase secondary = ActionPhase.Idle) =>
            input.UpdateMenuPointer(target, aim, new(aim, (100, 100)), 0,
                mapped: new(null, 0, default, new(secondary, 0), default, new(middle, 0)));

        Sample(ActionPhase.Idle);
        Sample(ActionPhase.Pressed);
        Sample(ActionPhase.Held, ActionPhase.Pressed);
        Sample(ActionPhase.Released, ActionPhase.Released);
        Sample(ActionPhase.Pressed);
        Sample(ActionPhase.Cancelled);
        if (input.MenuGestureActive || !probe.Events.SequenceEqual(new[]
            {
                (true, EnumMouseButton.Middle, false), (false, EnumMouseButton.Middle, false),
                (true, EnumMouseButton.Middle, false), (false, EnumMouseButton.Middle, true)
            })) return false;

        var gesture = new MenuGuiPointer.WorldGesture(default, EnumMouseButton.Middle, null, input);
        var keys = client.api.Input.KeyboardKeyState;
        const int shift = (int)GlKeys.LShift, ctrl = (int)GlKeys.LControl;
        var original = (keys[shift], keys[ctrl]);
        bool Check(bool physicalShift, bool physicalCtrl, VrCommand modifier, InputContext context)
        {
            (keys[shift], keys[ctrl]) = (physicalShift, physicalCtrl);
            var actions = new ActionBuffer();
            actions.Sample(modifier, false, 0, null);
            actions.Sample(modifier, false, 1, null);
            input.Frame = input.Frame with { Owner = new(context, client), Actions = actions.Publish() };
            bool observed = false;
            var failure = new InvalidOperationException();
            try
            {
                gesture.Dispatch(client, () =>
                {
                    var live = client.api.Input.KeyboardKeyState;
                    observed = live[shift] == (physicalShift || context == InputContext.Menu && modifier == VrCommands.ShiftClick)
                        && live[ctrl] == (physicalCtrl || context == InputContext.Menu && modifier == VrCommands.CtrlClick);
                    throw failure;
                });
            }
            catch (InvalidOperationException ex) when (ReferenceEquals(ex, failure)) { }
            return observed && (keys[shift], keys[ctrl]) == (physicalShift, physicalCtrl);
        }
        try
        {
            return Check(false, false, VrCommands.ShiftClick, InputContext.Menu)
                && Check(false, false, VrCommands.CtrlClick, InputContext.Menu)
                && Check(true, false, VrCommands.CtrlClick, InputContext.Menu)
                && Check(false, false, VrCommands.ShiftClick, InputContext.Gameplay);
        }
        finally { (keys[shift], keys[ctrl]) = original; }
    }

    private sealed class PointerProbe(ICoreClientAPI api) : GuiElement(api, ElementBounds.Fixed(0, 0, 100, 100))
    {
        internal readonly List<(bool Down, EnumMouseButton Button, bool Outside)> Events = [];
        public override void OnMouseDown(ICoreClientAPI api, MouseEvent e)
        {
            Events.Add((true, e.Button, e.X < 0));
            e.Handled = true;
        }
        public override void OnMouseUp(ICoreClientAPI api, MouseEvent e) => Events.Add((false, e.Button, e.X < 0));
    }
}
