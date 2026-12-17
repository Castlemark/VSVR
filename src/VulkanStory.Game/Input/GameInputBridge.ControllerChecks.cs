using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    internal static void CheckControllerBindings()
    {
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException($"Controller bindings: {message}");
        }

        const string profile = VrControls.Frame;
        var device = new VrDevice(profile, profile, VrControls.Supported(profile));
        var swapped = new VrLayouts
        {
            [profile] = new()
            {
                [VrCommands.Movement.Id] = new VrBinding(nameof(VrControl.RightStick)),
                [VrCommands.Turning.Id] = new VrBinding(nameof(VrControl.LeftStick)),
                [VrCommands.Jump.Id] = new VrBinding(nameof(VrControl.RightA), nameof(VrControl.TurningStickClick)),
                [VrCommands.Sneak.Id] = null
            }
        };
        var layout = new VrResolvedLayout(swapped, device);
        Require(layout.Assignment(VrCommands.Sprint)?.Source == VrControl.MovementStickClick &&
            layout.Resolve(VrCommands.Sprint)?.Source == VrControl.RightStickClick &&
            layout.Resolve(VrCommands.Jump)?.ModifierSource == VrControl.LeftStickClick &&
            layout.Resolve(VrCommands.Sneak) == null, "swapped stick roles, modifier or explicit unbind");
        swapped[profile][VrCommands.Inventory.Id] = new VrBinding(nameof(VrControl.RightStickClick));
        Require(new VrResolvedLayout(swapped, device).Resolve(VrCommands.Sprint) == null &&
            layout.Resolve(VrCommands.Sprint) != null, "fixed override or snapshot isolation");
        var mixed = new VrResolvedLayout(null, device with { LeftProfile = VrControls.Touch });
        Require(mixed.Resolve(VrCommands.Movement)?.Source == VrControl.LeftStick &&
            mixed.Resolve(VrCommands.Sprint)?.Source == VrControl.LeftStickClick &&
            mixed.Resolve(VrCommands.Inventory)?.Source == VrControl.RightY, "mixed profile selection");
        var fixedTrigger = new VrLayouts
        {
            [profile] = new() { [VrCommands.Jump.Id] = new VrBinding(nameof(VrControl.LeftTrigger)) }
        };
        var leftPrimary = new VrResolvedLayout(fixedTrigger, device);
        var rightPrimary = new VrResolvedLayout(fixedTrigger, device with { RightPrimaryHand = true });
        Require(leftPrimary.Assignment(VrCommands.PrimaryWorld)?.Source == VrControl.PrimaryTrigger &&
            leftPrimary.Resolve(VrCommands.PrimaryWorld) == null &&
            rightPrimary.Resolve(VrCommands.PrimaryWorld)?.Source == VrControl.RightTrigger &&
            rightPrimary.Resolve(VrCommands.SecondaryWorld) == null, "hand swap lost or duplicated a trigger role");

        var resolver = new InputResolver();
        var gameplay = new Ownership(InputContext.Gameplay, new object());
        var hand = new XrRuntime.HandTracking(profile, default, default, 0, false, null,
            Stick: Vector2.Zero, A: false, B: false, X: false, Y: false, StickClick: false);
        var idle = new XrRuntime.TrackingFrame(1, 1, 1, true, default, hand, hand, 1);
        var moving = idle with { Left = hand with { Stick = Vector2.UnitY } };
        var click = moving with { Left = moving.Left with { StickClick = true } };
        resolver.Resolve(idle, null, gameplay);
        resolver.Resolve(click, null, gameplay);
        resolver.Resolve(moving, null, gameplay);
        Require(resolver.SprintDown, "Movement Stick Click did not latch");
        var unrelated = new VrLayouts { [profile] = new() { [VrCommands.Inventory.Id] = null } };
        resolver.Resolve(moving with { RightPrimaryHand = true, Right = hand with { Bumper = null } }, unrelated, gameplay);
        Require(resolver.SprintDown && !resolver.BindingsChanged, "unrelated changes interrupted travel");
        var noJump = new VrLayouts { [profile] = new() { [VrCommands.Jump.Id] = null } };
        resolver.Resolve(moving, noJump, gameplay);
        Require(resolver.SprintDown && resolver.BindingsChanged, "Jump changes must invalidate sequences only");
        resolver.Resolve(click, noJump, gameplay);
        Require(!resolver.SprintDown, "second click did not unlatch");
        resolver.Resolve(moving, noJump, gameplay);
        resolver.Resolve(click, noJump, gameplay);
        resolver.Resolve(idle, noJump, gameplay);
        Require(!resolver.SprintDown, "neutral movement did not stop Sprint");

        resolver.Resolve(click, noJump, gameplay);
        resolver.Resolve(click with { Focused = false }, noJump, default);
        Require(!resolver.SprintDown && resolver.Actions.Current.Movement.Phase == ActionPhase.Cancelled,
            "focus loss did not cancel travel");
        resolver.Resolve(click, noJump, gameplay);
        Require(!resolver.SprintDown && !resolver.Actions.Current.Movement.Active, "held inputs resumed without release");
        var fallback = idle with { Left = hand with { StickClick = null } };
        resolver.Resolve(fallback, null, gameplay);
        resolver.Resolve(fallback with { Right = hand with { X = true } }, null, gameplay);
        Require(resolver.SprintDown, "X fallback did not activate");
        resolver.Resolve(fallback, null, gameplay);
        Require(!resolver.SprintDown, "X fallback latched");

        var chord = new VrLayouts
        {
            [profile] = new() { [VrCommands.Inventory.Id] = new VrBinding(nameof(VrControl.RightA), nameof(VrControl.RightB)) }
        };
        resolver.Resolve(idle, chord, gameplay);
        resolver.Resolve(idle with { Right = hand with { A = true, B = true } }, chord, gameplay);
        var actions = resolver.Actions.Current;
        Require(actions.Inventory.Active && !actions.Jump.Active && !actions.Sneak.Active, "simultaneous chord leaked a press");
        resolver.Resolve(idle with { Right = hand with { A = true } }, chord, gameplay);
        Require(!resolver.Actions.Current.Inventory.Active && !resolver.Actions.Current.Jump.Active,
            "modifier release promoted a held button");

        var menu = new Ownership(InputContext.Menu, new object(), DialogToggle: VrCommands.Inventory);
        var shared = new VrLayouts
        {
            [profile] = new() { [VrCommands.PrimaryClick.Id] = new VrBinding(nameof(VrControl.RightY)) }
        };
        resolver.Resolve(idle, shared, menu);
        resolver.Resolve(idle with { Right = hand with { Y = true } }, shared, menu);
        Require(resolver.Actions.Current[VrCommands.PrimaryClick].Active && !resolver.Actions.Current.Inventory.Active,
            "foreground shortcut intercepted a menu click");
    }
}
