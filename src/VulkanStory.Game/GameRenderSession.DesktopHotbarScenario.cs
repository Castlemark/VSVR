using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private ClientMain? desktopHotbarWorld;
    private int desktopOriginalSlot;
    private int desktopBeforeSlot;
    private int desktopHotbarFrames;

    private void ObserveDesktopHotbarScenario()
    {
        var world = HeadlessGameBindings.CurrentRunningClient();
        if (headlessDone || !diagnosticWorldReady ||
            world is not { IsSingleplayer: true, BlocksReceivedAndLoaded: true }) return;
        try
        {
            Require(Device.OpenXr == null, "Desktop hotbar check requires OpenXR to be off.");
            var manager = world.player.InventoryManager;
            if (desktopHotbarWorld == null)
            {
                desktopHotbarWorld = world;
                desktopOriginalSlot = manager.ActiveHotbarSlotNumber;
            }
            if (++desktopHotbarFrames == 30)
            {
                desktopBeforeSlot = manager.ActiveHotbarSlotNumber;
                SaveDesktopHotbarFrame("before");
                var (width, height) = Window.PixelSize;
                float sensitivity = ClientSettings.MouseWheelSensivity;
                Require(float.IsFinite(sensitivity) && sensitivity > 0, "Desktop scroll sensitivity is not positive.");
                Input.Input.InjectPhysicalMouseWheel(1.01f / sensitivity, width / 2f, height / 2f);
            }
            if (desktopHotbarFrames != 50) return;
            int after = manager.ActiveHotbarSlotNumber;
            Require(after != desktopBeforeSlot, "Desktop scroll did not change the active hotbar slot.");
            SaveDesktopHotbarFrame("after");
            workspaceChecks.Add(new
            {
                scenario = "DesktopHotbar", status = "pass", detail = new { before = desktopBeforeSlot, after }
            });
            workspaceStage = WorkspaceScenario.Done;
            FinishDialogWorkspaceScenario(null);
        }
        catch (Exception error) { FinishDialogWorkspaceScenario(error); }
    }

    private void SaveDesktopHotbarFrame(string step)
    {
        var (width, height, pixels) = ReadCapturedFrame();
        WriteHeadlessPng(Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"desktop-hotbar-{step}.png"),
            width, height, pixels);
    }

    private void RestoreDesktopHotbarScenario()
    {
        if (desktopHotbarWorld is not { } world) return;
        desktopHotbarWorld = null;
        world.player.InventoryManager.ActiveHotbarSlotNumber = desktopOriginalSlot;
    }
}
