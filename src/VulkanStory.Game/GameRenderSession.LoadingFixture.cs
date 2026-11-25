using HarmonyLib;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool LoadingFixture =
        Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_LOADING_HANDOFF") == "1";
    private bool fixtureRightEyeSkipped;
    private string? loadingFixtureScreen, lastLoadingFixtureSample;
    private static readonly string? StockHandoffSave =
        Environment.GetEnvironmentVariable("VULKANSTORY_HEADLESS_STOCK_MENU_HANDOFF_SAVE");
    private bool stockHandoffMenuPassed, stockHandoffStarted, stockHandoffHeld, stockBackdropSubmittedThisFrame;
    private GuiScreenRunningGame? stockHandoffDepartingScreen;

    private static class StockHandoffArgs
    {
        internal static readonly AccessTools.FieldRef<StartServerArgs, List<string>> DisabledMods =
            AccessTools.FieldRefAccess<StartServerArgs, List<string>>("DisabledMods");
        internal static readonly AccessTools.FieldRef<StartServerArgs, List<string>> ClientModPaths =
            AccessTools.FieldRefAccess<StartServerArgs, List<string>>("ClientModPaths");
    }

    private void TryStartStockHandoff(ScreenManager manager)
    {
        if (!stockHandoffMenuPassed || stockHandoffStarted || !LoadingFixture ||
            !HeadlessHarnessOptions.KeepWindowHidden || Device.OpenXr is not SimulatedXrRuntime ||
            StockHandoffSave is not { Length: > 0 } path) return;
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path) != "handoff-disposable.vcdbs" || !File.Exists(path))
            throw new InvalidOperationException("The disposable stock-menu handoff fixture is missing or invalid.");
        stockHandoffStarted = true;
        Console.WriteLine("[VulkanStory stock menu handoff] Opening the disposable copy after the menu check.");
        ScreenManager.EnqueueMainThreadTask(() =>
        {
            var args = new StartServerArgs { SaveFileLocation = path, Language = ClientSettings.Language };
            StockHandoffArgs.DisabledMods(args) = ClientSettings.DisabledMods;
            StockHandoffArgs.ClientModPaths(args) = new List<string>(ClientSettings.ModPaths);
            manager.ConnectToSingleplayer(args);
        });
    }

    private bool SkipFixtureGameplayRightEye()
    {
        if (!LoadingFixture || Device.OpenXr is not SimulatedXrRuntime || fixtureRightEyeSkipped ||
            composition?.Holding == true) return false;
        fixtureRightEyeSkipped = true;
        loadingFixtureScreen = "IncompleteGameplayPair";
        return true;
    }

    private void TraceLoadingFixture()
    {
        if (!LoadingFixture || Device.OpenXr is not SimulatedXrRuntime xr) return;
        if (stockHandoffStarted)
        {
            if (loadingFixtureScreen == "IncompleteGameplayPair")
            {
                if (!stockBackdropSubmittedThisFrame || worldPairCopiedThisFrame ||
                    xr.FrameStatus != "Simulated stereo menu projection and panel copied.")
                    throw new InvalidOperationException("The stock backdrop was not presented for the incomplete gameplay pair.");
                stockHandoffHeld = true;
            }
            if (stockHandoffDepartingScreen == null && worldPairCopiedThisFrame &&
                xr.FrameStatus == "Simulated stereo scene copied.")
            {
                if (!stockHandoffHeld || stockBackdropSubmittedThisFrame)
                    throw new InvalidOperationException("Gameplay replaced the menu without the required incomplete-pair hold.");
                var manager = ClientProgram.screenManager;
                stockHandoffDepartingScreen = ActiveScreen(manager) as GuiScreenRunningGame
                    ?? throw new InvalidOperationException("The disposable world did not reach its running screen.");
                var screen = stockHandoffDepartingScreen;
                Console.WriteLine("[VulkanStory stock menu handoff] Gameplay pair submitted; returning through stock soft exit.");
                ScreenManager.EnqueueMainThreadTask(() => screen.ExitOrRedirect(false, "stock menu backdrop check", EnumExitMode.SoftExit));
            }
            if (stockHandoffDepartingScreen != null && !platform.IsServerRunning && Temporal.CurrentClient == null &&
                HeadlessGameBindings.CurrentRunningClient() == null && ActiveScreen(ClientProgram.screenManager) is
                    { IsOpened: true, ShowMainMenu: true } && !worldPairCopiedThisFrame && stockBackdropSubmittedThisFrame &&
                xr.FrameStatus == "Simulated stereo menu projection and panel copied.")
            {
                Console.WriteLine("[VulkanStory stock menu handoff] PASS: stock backdrop retained, then both gameplay eyes submitted.");
                Console.WriteLine("[VulkanStory stock menu handoff] PASS: stock backdrop restored after returning to the main menu.");
                Input.RequestWindowExit();
            }
        }
        string sample = $"{loadingFixtureScreen}; overlay={xr.MenuOverlaySubmitted}; {xr.FrameStatus}";
        if (sample == lastLoadingFixtureSample) return;
        lastLoadingFixtureSample = sample;
        Console.WriteLine("[VulkanStory loading fixture] " + sample);
    }
}
