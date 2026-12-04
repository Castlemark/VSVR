using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private ClientMain? desktopHotbarWorld;
    private int desktopOriginalSlot;
    private int desktopBeforeSlot;
    private int desktopHotbarFrames;
    private int desktopAfterSlot;
    private int desktopBeforeAim, desktopAfterAim;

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
            if (++desktopHotbarFrames == 29)
                CrosshairFixtureMouseGrabbed = true;
            if (desktopHotbarFrames == 30)
            {
                desktopBeforeSlot = manager.ActiveHotbarSlotNumber;
                desktopBeforeAim = SaveDesktopHotbarFrame("before");
                var (width, height) = Window.PixelSize;
                float sensitivity = ClientSettings.MouseWheelSensivity;
                Require(float.IsFinite(sensitivity) && sensitivity > 0, "Desktop scroll sensitivity is not positive.");
                Input.Input.InjectPhysicalMouseWheel(1.01f / sensitivity, width / 2f, height / 2f);
            }
            if (desktopHotbarFrames == 50)
            {
                desktopAfterSlot = manager.ActiveHotbarSlotNumber;
                Require(desktopAfterSlot != desktopBeforeSlot, "Desktop scroll did not change the active hotbar slot.");
                desktopAfterAim = SaveDesktopHotbarFrame("after");
                CrosshairFixtureMouseGrabbed = false;
            }
            if (desktopHotbarFrames != 51) return;
            Require(!world.MouseGrabbed, "The desktop visibility check requires an ungrabbed mouse.");
            int hiddenAim = SaveDesktopHotbarFrame("ungrabbed");
            Require(desktopBeforeAim >= 45 && desktopAfterAim >= 45 && hiddenAim <= 20,
                $"Desktop crosshair was not centered and gated by the stock grab state: {desktopBeforeAim}/{desktopAfterAim}/{hiddenAim}.");
            workspaceChecks.Add(new
            {
                scenario = "DesktopHotbar", status = "pass", detail = new
                {
                    before = desktopBeforeSlot, after = desktopAfterSlot, desktopBeforeAim, desktopAfterAim, hiddenAim
                }
            });
            workspaceStage = WorkspaceScenario.Done;
            FinishDialogWorkspaceScenario(null);
        }
        catch (Exception error) { FinishDialogWorkspaceScenario(error); }
    }

    private int SaveDesktopHotbarFrame(string step)
    {
        var (width, height, pixels) = ReadCapturedFrame();
        WriteHeadlessPng(Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"desktop-hotbar-{step}.png"),
            width, height, pixels);
        // Stock artwork has four bright arms, two pixels wide, centered in a 32 px quad.
        int samples = 0;
        int Luma(int x, int y)
        {
            int p = ((height / 2 + y) * width + width / 2 + x) * 4;
            return (pixels[p] + pixels[p + 1] + pixels[p + 2]) / 3;
        }
        foreach (int side in new[] { -1, 1 })
        for (int d = 5; d <= 10; d++)
        for (int s = -1; s <= 0; s++)
        {
            int t = side * d;
            if (Luma(t, s) - (Luma(t, -3) + Luma(t, 2)) / 2 >= 35) samples += 2;
            if (Luma(s, t) - (Luma(-3, t) + Luma(2, t)) / 2 >= 35) samples += 2;
        }
        return samples;
    }

    private void RestoreDesktopHotbarScenario()
    {
        CrosshairFixtureMouseGrabbed = false;
        if (desktopHotbarWorld is not { } world) return;
        desktopHotbarWorld = null;
        world.player.InventoryManager.ActiveHotbarSlotNumber = desktopOriginalSlot;
    }
}
