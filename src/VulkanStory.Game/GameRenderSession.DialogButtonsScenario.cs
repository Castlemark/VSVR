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
            [VrCommands.Character.Id] = new VrBinding(nameof(VrControl.RightX), nameof(VrControl.RightBumper))
        }
    };

    private ReplayStep[] DialogButtonSteps(ClientMain world)
    {
        const int frames = 45;
        var pause = FindScenarioPauseMenu(world);
        GuiDialog? inventory = null;
        List<ReplayStep> steps = [];
        Pair("Inventory", VrCommands.Inventory, d => d is GuiDialogInventory, Inventory, nested: true);
        Pair("WorldMap", VrCommands.WorldMap, d => d is GuiDialogWorldMap,
            (input, down) => input with { Right = input.Right with { Menu = down } });
        Tap("Character/Unmodified", Character, Gameplay);
        Pair("Character", VrCommands.Character, d => d is GuiDialogCharacter, Character, modified: true);
        Pair("Pause", VrCommands.Pause, d => d == pause,
            (input, down) => input with { Left = input.Left with { Menu = down } });
        return [.. steps];

        static XrRuntime.TrackingFrame Inventory(XrRuntime.TrackingFrame input, bool down) =>
            input with { Right = input.Right with { Y = down } };
        static XrRuntime.TrackingFrame Character(XrRuntime.TrackingFrame input, bool down) =>
            input with { Right = input.Right with { X = down } };

        bool Gameplay() => !world.IsPaused && Input.Input.OwnsGameplay(world);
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
