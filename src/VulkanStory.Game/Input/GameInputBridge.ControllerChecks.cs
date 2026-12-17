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
        var missingY = device with { LeftProfile = VrControls.Touch, Available = (device.Available & ~VrControl.RightY) | VrControl.LeftY };
        Require(new VrResolvedLayout(null, missingY).Resolve(VrCommands.Inventory)?.Source == VrControl.LeftY,
            "missing right Y did not fall back to left Y");
        var pair = device with { LeftProfile = VrControls.Touch, Available =
            (VrControls.Supported(VrControls.Touch) & VrControls.Left) | (device.Available & ~VrControls.Left) };
        var split = new VrLayouts
        {
            [VrControls.Touch] = new() { [VrCommands.Turning.Id] = new VrBinding(nameof(VrControl.LeftStick)) },
            [profile] = new()
            {
                [VrCommands.Movement.Id] = new VrBinding(nameof(VrControl.RightStick)),
                [VrCommands.Jump.Id] = new VrBinding(nameof(VrControl.RightA), nameof(VrControl.MovementStickClick)),
                [VrCommands.Sneak.Id] = null
            }
        };
        var merged = new VrResolvedLayout(split, pair);
        Require(merged.Resolve(VrCommands.Turning)?.Source == VrControl.LeftStick &&
            merged.Resolve(VrCommands.Movement)?.Source == VrControl.RightStick &&
            merged.Resolve(VrCommands.Sprint)?.Source == VrControl.RightStickClick &&
            merged.Resolve(VrCommands.Jump)?.ModifierSource == VrControl.RightStickClick &&
            merged.Resolve(VrCommands.Sneak) == null, "mixed stick swap did not precede click resolution");
        var disconnected = new VrResolvedLayout(split, pair with { Available = pair.Available & ~VrControl.RightStickClick });
        Require(disconnected.Resolve(VrCommands.Sprint)?.Source == VrControl.RightX &&
            new VrResolvedLayout(split, pair).Resolve(VrCommands.Sprint)?.Source == VrControl.RightStickClick,
            "reconnecting the movement click did not restore its role");
        var moveLeft = split.Preview(pair.ForProfile(VrControls.Touch), VrCommands.Movement,
            new VrBinding(nameof(VrControl.LeftStick)));
        Require(moveLeft.Issue != null, "mixed profile editor accepted a shadowed axis");
        var crossHand = new VrLayouts
        {
            [VrControls.Touch] = new() { [VrCommands.Character.Id] = new VrBinding(nameof(VrControl.MovementStickClick)) }
        };
        var moveRight = crossHand.Preview(pair.ForProfile(profile), VrCommands.Movement,
            new VrBinding(nameof(VrControl.RightStick)));
        Require(moveRight.Conflicts.Contains(VrCommands.Turning) && moveRight.Affected.Contains(VrCommands.Character),
            "mixed profile editor missed the other hand's lost role");

        var edits = new VrLayouts
        {
            [profile] = new()
            {
                [VrCommands.Inventory.Id] = new VrBinding(nameof(VrControl.RightStickClick)),
                [VrCommands.Jump.Id] = new VrBinding(nameof(VrControl.RightA), nameof(VrControl.TurningStickClick))
            }
        };
        var move = edits.Preview(device, VrCommands.Movement, new VrBinding(nameof(VrControl.RightStick)));
        Require(move.Issue == null && move.RequiresConfirmation && move.Conflicts.SequenceEqual([VrCommands.Turning]) &&
            move.Affected.Length == 2 && move.Affected.Contains(VrCommands.Sprint) && move.Affected.Contains(VrCommands.Jump) &&
            edits[profile].Count == 2, "preview missed direct, click or modifier conflicts or changed the layout");
        edits.Apply(move);
        var changed = new VrResolvedLayout(edits, device);
        Require(edits[profile][VrCommands.Turning.Id] == null && !edits[profile].ContainsKey(VrCommands.Sprint.Id) &&
            changed.Resolve(VrCommands.Sprint) == null && changed.Resolve(VrCommands.Jump) == null &&
            changed.Assignment(VrCommands.Jump)?.ModifierSource == VrControl.TurningStickClick,
            "replacement erased a role or failed to suppress the displaced axis");
        edits.Apply(edits.Preview(device, VrCommands.Movement, null, restore: true));
        edits.Apply(edits.Preview(device, VrCommands.Turning, null, restore: true));
        var restored = new VrResolvedLayout(edits, device);
        Require(edits[profile].Count == 2 && restored.Resolve(VrCommands.Sprint)?.Source == VrControl.LeftStickClick &&
            restored.Resolve(VrCommands.Jump)?.ModifierSource == VrControl.RightStickClick,
            "restoring defaults did not recover displaced roles");
        Require(edits.Preview(device, VrCommands.Jump, new VrBinding(nameof(VrControl.LeftTrigger),
            nameof(VrControl.PrimaryTrigger))).Issue != null, "role allowed as its own modifier");
        var clear = edits.Preview(device, VrCommands.Turning, null);
        Require(clear.RequiresConfirmation && clear.Conflicts.Length == 0 &&
            clear.Affected.SequenceEqual([VrCommands.Jump]), "clearing an axis silently disabled its modifier");
        var replace = edits.Preview(device, VrCommands.Sneak, new VrBinding(nameof(VrControl.MovementStickClick)));
        Require(replace.RequiresConfirmation && replace.Conflicts.SequenceEqual([VrCommands.Sprint]),
            "direct role replacement was not disclosed");
        edits.Apply(replace);
        Require(edits[profile][VrCommands.Sprint.Id] == null &&
            new VrResolvedLayout(edits, device).Resolve(VrCommands.Sneak)?.Source == VrControl.LeftStickClick,
            "confirmed replacement did not apply the preview");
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
        var mixedIdle = idle with { Left = hand with { Profile = VrControls.Touch } };
        var mixedChord = new VrLayouts
        {
            [profile] = new() { [VrCommands.Inventory.Id] = new VrBinding(nameof(VrControl.RightA), nameof(VrControl.MovementStickClick)) }
        };
        var modifier = mixedIdle with { Left = mixedIdle.Left with { StickClick = true } };
        var heldA = mixedIdle with { Right = hand with { A = true } };
        resolver.Resolve(mixedIdle, mixedChord, gameplay);
        resolver.Resolve(modifier, mixedChord, gameplay);
        resolver.Resolve(heldA with { Left = modifier.Left }, mixedChord, gameplay);
        Require(resolver.Actions.Current.Inventory.Active && !resolver.Actions.Current.Jump.Active,
            "mixed-profile modifier did not take precedence");
        resolver.Resolve(heldA, mixedChord, gameplay);
        Require(!resolver.Actions.Current.Inventory.Active && !resolver.Actions.Current.Jump.Active,
            "releasing the other hand's modifier promoted the held button");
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
        Require(new VrResolvedLayout(shared, resolver.Device).MenuOverride(VrCommands.Inventory) == VrCommands.PrimaryClick,
            "menu priority differs from the binding preview");

        var dialog = menu with { Content = new object(), AllowWorldShortcuts = true };
        var next = dialog with { Content = new object() };
        var controls = new VrLayouts
        {
            [profile] = new()
            {
                [VrCommands.ShiftClick.Id] = new VrBinding(nameof(VrControl.RightB)),
                [VrCommands.MiddleClick.Id] = new VrBinding(nameof(VrControl.RightA)),
                [VrCommands.Character.Id] = new VrBinding(nameof(VrControl.RightX), nameof(VrControl.LeftStickClick))
            }
        };
        var held = idle with { Left = hand with { StickClick = true }, Right = hand with { A = true, B = true } };
        resolver.Resolve(idle, controls, dialog);
        resolver.Resolve(held, controls, dialog);
        Require(resolver.Actions.Current[VrCommands.MiddleClick].Active && !resolver.Actions.Current.Jump.Active,
            "middle click did not take menu ownership");
        resolver.Resolve(held, controls, next);
        Require(resolver.Actions.Current[VrCommands.ShiftClick].Phase == ActionPhase.Held &&
            !resolver.Actions.Current[VrCommands.MiddleClick].Active, "dialog switch lost the modifier or carried the click");
        resolver.Resolve(held with { Right = held.Right with { X = true } }, controls, next);
        Require(resolver.Actions.Current[VrCommands.Character].Phase == ActionPhase.Pressed,
            "dialog switch required releasing a held chord modifier");
        resolver.Resolve(held, controls, next with { Context = InputContext.BindingCapture, AllowWorldShortcuts = false });
        resolver.Resolve(held, controls, next);
        Require(!resolver.Actions.Current[VrCommands.ShiftClick].Active, "capture leaked a modifier");
        resolver.Resolve(held, controls, gameplay);
        Require(!resolver.Actions.Current.Jump.Active && !resolver.Actions.Current.Sneak.Active,
            "menu controls became gameplay holds without release");
        var editing = dialog with { AllowWorldShortcuts = false, DialogToggle = null };
        resolver.Resolve(idle, controls, editing);
        resolver.Resolve(idle with { Right = hand with { Y = true } }, controls, editing);
        Require(!resolver.Actions.Current.Inventory.Active, "text entry accepted an inventory shortcut");
        resolver.Resolve(idle, controls, dialog);
        resolver.Resolve(held, controls, dialog);
        resolver.Resolve(held with { Focused = false }, controls, default);
        resolver.Resolve(held, controls, dialog);
        Require(!resolver.Actions.Current[VrCommands.ShiftClick].Active &&
            !resolver.Actions.Current[VrCommands.MiddleClick].Active, "focus recovery replayed a held menu gesture");
    }
}
