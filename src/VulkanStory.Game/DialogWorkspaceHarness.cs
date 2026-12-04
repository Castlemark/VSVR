using HarmonyLib;
using Vintagestory.API.Config;
using Vintagestory.Client;
using Vintagestory.Common;

namespace VulkanStory.Game;

internal static class DialogWorkspaceHarness
{
    internal static readonly bool Enabled =
        Environment.GetEnvironmentVariable("VULKANSTORY_DIALOG_WORKSPACE_HARNESS") == "1";
    internal static readonly bool InventoryShelf = Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_INVENTORY_SHELF_HARNESS") == "1";
    internal static readonly bool DesktopHotbar = Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_DESKTOP_HOTBAR_HARNESS") == "1";
    private const string World = "PCVR_Disposable_Test_2026-11-06";
    private static string profile = "";
    private static string database = "";

    internal static void Install(string gameDirectory)
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        profile = Path.Combine(appData, "VintagestoryData");
        database = Path.Combine(profile, "Saves", World + ".vcdbs");
        string[] args = Environment.GetCommandLineArgs();
        if (!OperatingSystem.IsWindows() || !HeadlessHarnessOptions.KeepWindowHidden ||
            HeadlessHarnessOptions.Stereo == DesktopHotbar ||
            (!DesktopHotbar && HeadlessHarnessOptions.StereoEyeSize != (3504, 3504)) ||
            HeadlessHarnessOptions.StereoRightEyeSize != default || HeadlessHarnessOptions.CommandScriptPath != null ||
            HeadlessHarnessOptions.Scenario != null || HeadlessHarnessOptions.MainMenuContext)
            throw new InvalidOperationException("Dialog Workspace requires a hidden desktop hotbar run or 3504x3504 simulated stereo, with no general harness scenario.");
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory)),
                Path.Combine(appData, "Vintagestory"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Dialog Workspace requires the normal game installation.");
        if (args is not [_, "--logPath", _, "--openWorld", World])
            throw new InvalidOperationException("Dialog Workspace refused an unexpected game argument list.");
        if (!File.Exists(database) || !File.Exists(Path.Combine(profile, "clientsettings.json")))
            throw new InvalidOperationException("Dialog Workspace requires the existing normal profile and its designated disposable save.");

        // The game can flush settings during startup, ordinary frames and after renderer shutdown.
        // Keep this process-local guard installed until the owned client exits.
        var harmony = new Harmony("vulkanstory.harness.dialog-workspace");
        Patch(typeof(SettingsBase), nameof(SettingsBase.Save), [typeof(bool)], nameof(SuppressSave));
        Patch(typeof(ScreenManager), nameof(ScreenManager.ConnectToSingleplayer), [typeof(StartServerArgs)], nameof(RequireDisposableWorld));
        // Both stock StoreModConfig overloads, including its shared generic method, use this endpoint.
        Patch(typeof(File), nameof(File.WriteAllText), [typeof(string), typeof(string)], nameof(ProtectSettingsPath));
        Patch(typeof(File), nameof(File.WriteAllText), [typeof(string), typeof(string), typeof(System.Text.Encoding)], nameof(ProtectSettingsPath));

        void Patch(Type owner, string method, Type[] parameters, string prefix) =>
            harmony.Patch(AccessTools.DeclaredMethod(owner, method, parameters) ??
                throw new MissingMethodException(owner.FullName, method),
                prefix: new HarmonyMethod(typeof(DialogWorkspaceHarness), prefix));
    }

    private static bool SuppressSave(ref bool __result)
    {
        __result = true;
        return false;
    }

    private static void RequireDisposableWorld(StartServerArgs __0)
    {
        if (!string.Equals(GamePaths.DataPath, profile, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFullPath(__0.SaveFileLocation), database, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(database))
            throw new InvalidOperationException("Dialog Workspace harness refused to start a non-disposable world.");
    }

    private static bool ProtectSettingsPath(string __0)
    {
        string path = Path.GetFullPath(__0);
        return !path.StartsWith(Path.Combine(profile, "ModConfig") + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(Path.GetDirectoryName(path), profile, StringComparison.OrdinalIgnoreCase);
    }
}
