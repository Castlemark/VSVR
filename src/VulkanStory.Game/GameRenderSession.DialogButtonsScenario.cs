using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool DialogButtonsHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_DIALOG_BUTTONS") == "1";
    private static readonly VrLayouts DialogButtonLayout = new()
    {
        [VrControls.Frame] = new()
        {
            [VrCommands.Character.Id] = new VrBinding(nameof(VrControl.RightX), nameof(VrControl.RightBumper)),
            ["NextSlot"] = new VrBinding(nameof(VrControl.LeftDpadRight)),
            ["PreviousSlot"] = new VrBinding(nameof(VrControl.LeftDpadLeft)),
            [VrCommands.Back.Id] = new VrBinding(nameof(VrControl.LeftDpadDown))
        }
    };

    private sealed class SearchDialog(ICoreClientAPI api) : GuiDialog(api)
    {
        public override string ToggleKeyCombinationCode => null!;
        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            SingleComposer = capi.Gui.CreateCompo("crouch-search", ElementBounds.Fixed(250, 180, 250, 60))
                .AddTextInput(ElementBounds.Fixed(5, 5, 240, 40), _ => { }, key: "search").Compose();
            SingleComposer.FocusElement(0);
        }
    }

    private ReplayStep[] DialogButtonSteps(ClientMain world)
    {
        const int frames = 45;
        ReplayCheck("DialogButtons/Pointer", Input.Input.CheckMenuPointerForHarness(world),
            new { middleClick = true, scopedModifiers = true });
        var pause = FindScenarioPauseMenu(world);
        GuiDialog? inventory = null;
        List<ReplayStep> steps = [];
        Pair("Inventory", VrCommands.Inventory, d => d is GuiDialogInventory, Inventory, nested: true);
        Pair("WorldMap", VrCommands.WorldMap, d => d is GuiDialogWorldMap, Map);
        Tap("Character/Unmodified", Character, Gameplay);
        Pair("Character", VrCommands.Character, d => d is GuiDialogCharacter, Character, modified: true);
        Pair("Pause", VrCommands.Pause, d => d == pause,
            (input, down) => input with { Left = input.Left with { Menu = down } });
        Cross<GuiDialogInventory, GuiDialogWorldMap>("InventoryToMap", Inventory, Map);
        Cross<GuiDialogWorldMap, GuiDialogInventory>("MapToInventory", Map, Inventory);
        Cross<GuiDialogInventory, GuiDialogCharacter>("InventoryToCharacter", Inventory, Character, true);
        var slots = world.player.InventoryManager;
        int original = slots.ActiveHotbarSlotNumber;
        Tap("Shortcuts/Inventory", Inventory, () => Input.Input.Frame.Owner.Content is GuiDialogInventory);
        Tap("Shortcuts/Next", Dpad(VrControl.LeftDpadRight), () =>
            slots.ActiveHotbarSlotNumber != original && !Input.Input.OwnsGameplay(world));
        Tap("Shortcuts/Previous", Dpad(VrControl.LeftDpadLeft), () =>
            slots.ActiveHotbarSlotNumber == original && !Input.Input.OwnsGameplay(world),
            cleanup: () => slots.ActiveHotbarSlotNumber = original);
        Tap("Shortcuts/Back", Dpad(VrControl.LeftDpadDown), Gameplay);
        Posture("Lower", true, false, Gameplay);
        Posture("Open", true, true, InventoryOwns);
        var search = new SearchDialog(world.api);
        Posture("Editing", true, true, () => search.SingleComposer.GetTextInput("search").HasFocus &&
            world.api.OpenedGuis.OfType<GuiDialogInventory>().Any(d => d.IsOpened()) && !Gameplay(), search);
        Posture("Rise", false, false, InventoryOwns);
        Posture("LowerAgain", true, false, InventoryOwns);
        Posture("Close", true, true, Gameplay);
        Posture("Release", false, false, Gameplay);
        return [.. steps];

        static Func<XrRuntime.TrackingFrame, bool, XrRuntime.TrackingFrame> Dpad(VrControl button) =>
            (input, down) => input with { Left = input.Left with { ExtraPressed = down ? (ulong)button : 0 } };
        static XrRuntime.TrackingFrame Map(XrRuntime.TrackingFrame input, bool down) =>
            input with { Right = input.Right with { Menu = down } };
        static XrRuntime.TrackingFrame Inventory(XrRuntime.TrackingFrame input, bool down) =>
            input with { Right = input.Right with { Y = down } };
        static XrRuntime.TrackingFrame Character(XrRuntime.TrackingFrame input, bool down) =>
            input with { Right = input.Right with { X = down } };

        bool Gameplay() => !world.IsPaused && Input.Input.OwnsGameplay(world);
        bool InventoryOwns() => Input.Input.Frame.Owner is { Content: GuiDialogInventory, AllowWorldShortcuts: true }
            && !Input.Input.OwnsGameplay(world);

        void Posture(string name, bool lowered, bool toggle, Func<bool> expectedOwner, SearchDialog? field = null)
        {
            int firstFailure = -1;
            steps.Add(new(frames, (frame, input) =>
            {
                // Change only height and Inventory. Never point, click or walk in the loaded save.
                if (lowered) input = input with { Head = input.Head with { Position = new System.Numerics.Vector3(0, 1, 0) } };
                return Inventory(input, toggle && frame is >= 12 and < 20);
            }, frame =>
            {
                if (frame == 0 && field != null) Require(field.TryOpen(), "Search dialog did not open.");
                var controls = world.EntityPlayer.Controls;
                var keys = world.api.Input.KeyboardKeyState;
                bool shift = controls.ShiftKey || keys[(int)GlKeys.LShift] || keys[(int)GlKeys.RShift];
                bool moving = controls.TriesToMove || controls.Jump || controls.Sprint || controls.Up || controls.Down;
                // Include every frame of each ownership handoff, not just the settled result.
                if (firstFailure < 0 && (shift || moving || (toggle || frame >= 12) && controls.Sneak != lowered))
                    firstFailure = frame;
                if (frame == frames - 1)
                {
                    ReplayCheck($"DialogButtons/Crouch/{name}", firstFailure < 0 && expectedOwner(),
                        new { firstFailure, controls.Sneak, shift, moving, gameplay = Gameplay(),
                            focused = field?.SingleComposer.GetTextInput("search").HasFocus });
                    field?.TryClose();
                }
            }));
        }

        void Cross<TFirst, TSecond>(string name,
            Func<XrRuntime.TrackingFrame, bool, XrRuntime.TrackingFrame> first,
            Func<XrRuntime.TrackingFrame, bool, XrRuntime.TrackingFrame> second, bool modified = false)
            where TFirst : GuiDialog where TSecond : GuiDialog
        {
            T? Open<T>() where T : GuiDialog => world.api.OpenedGuis.OfType<T>()
                .FirstOrDefault(d => d.IsOpened() && d.DialogType != EnumDialogType.HUD);
            Tap($"{name}/First", first, () => Open<TFirst>() != null && Open<TSecond>() == null);
            Tap($"{name}/Second", second, () => Open<TSecond>() != null && !Input.Input.OwnsGameplay(world), modified);
            Tap($"{name}/Reset", (input, _) => input, Gameplay, before: () =>
            {
                Open<TSecond>()?.TryClose();
                Open<TFirst>()?.TryClose();
            });
        }
        bool Owns(GuiDialog dialog, VrCommand command) => dialog.IsOpened() &&
            ReferenceEquals(Input.Input.Frame.Owner.Content, dialog) && Input.Input.Frame.Owner.DialogToggle == command &&
            !Input.Input.OwnsGameplay(world);

        void Pair(string name, VrCommand command, Predicate<GuiDialog> matches,
            Func<XrRuntime.TrackingFrame, bool, XrRuntime.TrackingFrame> press, bool modified = false, bool nested = false)
        {
            GuiDialog? Opened() => world.api.OpenedGuis.OfType<GuiDialog>().FirstOrDefault(d =>
                d.IsOpened() && d.DialogType != EnumDialogType.HUD && matches(d));
            bool Foreground() => Opened() is { } dialog && Owns(dialog, command);
            Tap($"{name}/Open", press, Foreground, modified);
            if (modified) Tap($"{name}/UnmodifiedClose", press, Foreground);
            if (nested)
            {
                Tap("Nested/Covered", press, () => inventory?.IsOpened() == true && Owns(pause, VrCommands.Pause),
                    before: () =>
                    {
                        inventory = Opened();
                        Require(inventory != null && pause.TryOpen(), "Could not cover Inventory with stock Pause.");
                    });
                Tap("Nested/Returned", (input, _) => input, () => !pause.IsOpened() &&
                    inventory != null && Owns(inventory, command), before: () => pause.TryClose());
            }
            Tap($"{name}/Close", press, () => Opened() == null && Gameplay(), modified,
                cleanup: () => Opened()?.TryClose());
        }

        void Tap(string name, Func<XrRuntime.TrackingFrame, bool, XrRuntime.TrackingFrame> press,
            Func<bool> expected, bool modified = false, Action? before = null, Action? cleanup = null)
        {
            steps.Add(new(frames, (frame, input) =>
            {
                input = input with { Left = input.Left with { ExtraAvailable =
                    (ulong)(VrControl.LeftDpadRight | VrControl.LeftDpadLeft | VrControl.LeftDpadDown) } };
                if (modified) input = input with { Right = input.Right with { Bumper = frame is >= 8 and < 24 } };
                return press(input, frame is >= 12 and < 20);
            }, frame =>
            {
                if (frame == 0) before?.Invoke();
                if (frame != frames - 1) return;
                bool pass = expected();
                var owner = Input.Input.Frame.Owner;
                ReplayCheck($"DialogButtons/{name}", pass, new { dialog = owner.Content?.GetType().Name,
                    toggle = owner.DialogToggle?.Id, gameplay = Gameplay() });
                if (!pass) cleanup?.Invoke();
            }));
        }
    }
}
