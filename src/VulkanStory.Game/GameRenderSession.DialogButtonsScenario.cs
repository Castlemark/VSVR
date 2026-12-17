using System.Numerics;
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
    private static readonly bool FlightHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_FLIGHT") == "1";
    private bool initialFlight;
    private (double X, double Y, double Z) flightStart;
    private double altitudeDrift;
    private static readonly VrCommand[] DialogButtons = [VrCommands.Inventory, VrCommands.WorldMap, VrCommands.Character, VrCommands.Pause];
    private static readonly VrLayouts DialogButtonLayout = new()
    {
        [VrControls.Frame] = new() { [VrCommands.Character.Id] = new VrBinding(nameof(VrControl.RightX)) }
    };
    private int dialogButtonFrame = -1;
    private bool dialogButtonFailed;

    private static IEnumerable<XrRuntime.TrackingFrame> DialogSamples(uint generation, bool flying = false)
    {
        var head = new XrRuntime.TrackedPose(new Vector3(0, 1.7f, 0), Quaternion.Identity, true, true);
        var neutral = new XrRuntime.HandTracking(VrControls.Frame, default, default, 0, false, 0,
            Stick: Vector2.Zero, A: false, B: false, X: false, Y: false, Menu: false);
        long time = 1;
        if (FlightHarness)
        {
            for (int i = 0; i < 450; i++)
            {
                int frame = i % 90;
                int phase = i / 90;
                int travel = phase - (flying ? 1 : 2);
                bool moving = travel is 0 or 1;
                bool jump = !moving && (frame is >= 12 and < 16 || i >= 90 && frame is >= 19 and < 23);
                float stick = moving && frame is >= 12 and < 48 ? (travel == 0 ? 1 : -1) : 0;
                yield return new(time, generation, 1, true, head, neutral with { Stick = new Vector2(0, stick) },
                    neutral with { A = jump }, 1);
                time += 11_111_111;
            }
            yield break;
        }
        foreach (var button in DialogButtons)
        for (int i = 0; i < 90; i++)
        {
            bool press = i % 45 is >= 12 and < 20;
            yield return new(time, generation, 1, true, head, neutral with { Menu = press && button == VrCommands.Pause },
                neutral with { Menu = press && button == VrCommands.WorldMap, Y = press && button == VrCommands.Inventory,
                    X = press && button == VrCommands.Character }, 1);
            time += 11_111_111;
        }
    }

    private void ObserveFlight()
    {
        if (Temporal.CurrentClient is not { } world) return;
        if (dialogButtonFrame < 0)
        {
            if (!worldPairComposedThisFrame || frontEndPanelRetained || world.IsPaused) return;
            Require(world.AllowFreemove && world.player.WorldData.CurrentGameMode == Vintagestory.API.Common.EnumGameMode.Creative,
                "Flight replay requires Creative mode with flight permitted.");
            initialFlight = world.player.WorldData.FreeMove;
            var xr = (SimulatedXrRuntime)Device.OpenXr!;
            xr.ReplayTracking(DialogSamples(xr.SessionGeneration, initialFlight));
            dialogButtonFrame = 0;
            return;
        }
        int segment = dialogButtonFrame++ / 90;
        int travel = segment - (initialFlight ? 1 : 2);
        bool flying = world.player.WorldData.FreeMove;
        if (travel is 0 or 1)
        {
            var pos = world.EntityPlayer.Pos;
            if (dialogButtonFrame % 90 == 1)
            {
                flightStart = (pos.X, pos.Y, pos.Z);
                altitudeDrift = 0;
            }
            altitudeDrift = Math.Max(altitudeDrift, Math.Abs(pos.Y - flightStart.Y));
            if (dialogButtonFrame % 90 != 0) return;
            double horizontal = Math.Sqrt(Math.Pow(pos.X - flightStart.X, 2) + Math.Pow(pos.Z - flightStart.Z, 2));
            bool level = flying && horizontal > .1 && altitudeDrift < .02;
            dialogButtonFailed |= !level;
            workspaceChecks.Add(new { scenario = travel == 0 ? "Flight/Forward" : "Flight/Backward",
                status = level ? "pass" : "fail", horizontal, altitudeDrift, pitch = pos.Pitch, flying });
            return;
        }
        if (dialogButtonFrame % 90 != 0) return;
        string phase = segment switch { 0 => "Single", 4 => "Restore", _ => "Toggle" };
        bool pass = flying == (phase == "Toggle" ? !initialFlight : initialFlight);
        dialogButtonFailed |= !pass;
        workspaceChecks.Add(new { scenario = $"Flight/{phase}", status = pass ? "pass" : "fail", flying });
        if (dialogButtonFrame < 450) return;
        Require(!dialogButtonFailed, "Expected paired Jump toggles and level joystick flight.");
        workspaceStage = WorkspaceScenario.Done;
        FinishDialogWorkspaceScenario(null);
    }

    private void ObserveDialogButtons()
    {
        if (Temporal.CurrentClient is not { } world) return;
        if (dialogButtonFrame < 0)
        {
            if (!worldPairComposedThisFrame || frontEndPanelRetained || world.IsPaused) return;
            var xr = (SimulatedXrRuntime)Device.OpenXr!;
            xr.ReplayTracking(DialogSamples(xr.SessionGeneration));
            dialogButtonFrame = 0;
            return;
        }
        int frame = dialogButtonFrame++;
        if (frame % 45 != 44) return;
        var command = DialogButtons[frame / 90];
        bool closing = frame % 90 == 89;
        var opened = world.api.OpenedGuis.OfType<GuiDialog>().FirstOrDefault(d => d.IsOpened() && d.DialogType != EnumDialogType.HUD &&
            (command == VrCommands.Inventory ? d is GuiDialogInventory :
                command == VrCommands.Character ? d is GuiDialogCharacter :
                command == VrCommands.WorldMap ? d is GuiDialogWorldMap : d.GetType().Name == "GuiDialogEscapeMenu"));
        bool pass = closing ? opened == null && !world.IsPaused && Input.Input.OwnsGameplay(world) : opened != null;
        dialogButtonFailed |= !pass;
        string name = command == VrCommands.Inventory ? "Inventory" : command == VrCommands.WorldMap ? "WorldMap" :
            command == VrCommands.Character ? "Character" : "Pause";
        workspaceChecks.Add(new { scenario = $"DialogButtons/{name}/{(closing ? "Close" : "Open")}",
            status = pass ? "pass" : "fail", detail = opened?.GetType().Name });
        if (dialogButtonFrame < 90 * DialogButtons.Length)
        {
            if (closing && !pass) opened?.TryClose();
            return;
        }
        Require(!dialogButtonFailed, "Expected each Steam Frame button to open and then close its dialog.");
        workspaceStage = WorkspaceScenario.Done;
        FinishDialogWorkspaceScenario(null);
    }
}
