using System.Text.Json;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private enum WorkspaceScenario { World, Pause, Settings, Inventory, Chest, Map, MapZoom, Closed, Done }
    private WorkspaceScenario workspaceStage;
    private readonly List<object> workspaceChecks = [];
    private GuiDialog? workspacePause, workspaceInventory, workspaceChest;
    private WorldMapManager? workspaceMap;
    private bool workspaceStageStarted;
    private int workspaceChestWait;
    private GuiElementMap? wheelTarget;
    private (float Before, float After) workspaceMapZoom;
    private string? workspaceChestUnavailable;

    private void PrepareDialogWorkspaceScenario()
    {
        var world = HeadlessGameBindings.CurrentRunningClient();
        if (headlessDone || workspaceStageStarted || !diagnosticWorldReady ||
            world is not { IsSingleplayer: true, BlocksReceivedAndLoaded: true }) return;
        try
        {
            scenarioGui ??= new();
            workspaceStageStarted = true;
            switch (workspaceStage)
            {
                case WorkspaceScenario.Pause:
                    workspacePause = FindScenarioPauseMenu(world);
                    Require(workspacePause.TryOpen(), "Stock Pause did not open.");
                    break;
                case WorkspaceScenario.Settings:
                    var method = AccessTools.Method(typeof(GuiCompositeSettings), "OpenSettingsMenu", [])
                        ?? throw new MissingMethodException("Original Settings entry is absent.");
                    Require(method.Invoke(ScenarioOptionsComposite(workspacePause!), null) is true,
                        "Stock nested Settings did not open.");
                    break;
                case WorkspaceScenario.Inventory:
                    Require(workspacePause!.OnEscapePressed(), "Stock Escape did not close Settings.");
                    workspaceInventory = scenarioGui.LoadedGuis(world)!.OfType<GuiDialogInventory>().Single();
                    Require(workspaceInventory.IsOpened() || workspaceInventory.TryOpen(), "Stock Inventory did not open.");
                    break;
                case WorkspaceScenario.Chest:
                    if (!TryOpenNearbyChest(world)) workspaceChestUnavailable = "No stock chest in reach of the saved player position.";
                    break;
                case WorkspaceScenario.Map:
                    workspaceChest?.TryClose();
                    workspaceInventory!.TryClose();
                    workspaceMap = world.api.ModLoader.GetModSystem<WorldMapManager>();
                    workspaceMap.ToggleMap(EnumDialogType.Dialog);
                    break;
                case WorkspaceScenario.MapZoom:
                    var map = MapElement();
                    wheelTarget = map;
                    workspaceMapZoom.Before = map.ZoomLevel;
                    MenuPanels.ScrollDialogWorkspaceForHarness(world, map);
                    workspaceMapZoom.After = map.ZoomLevel;
                    break;
                case WorkspaceScenario.Closed:
                    workspaceMap!.ToggleMap(EnumDialogType.Dialog);
                    break;
            }
        }
        catch (Exception error) { FinishDialogWorkspaceScenario(error); }
    }

    private void ObserveDialogWorkspaceScenario()
    {
        if (headlessDone || !workspaceStageStarted || !worldPairCopiedThisFrame || !diagnosticWorldReady) return;
        try
        {
            Require(Device.OpenXr is SimulatedXrRuntime xr && xr.EyeExtent(0) == (3504, 3504) &&
                xr.EyeExtent(1) == (3504, 3504), "Expected two simulated 3504x3504 eye copies.");
            object? detail = null;
            switch (workspaceStage)
            {
                case WorkspaceScenario.World:
                    Require(!MenuPanels.HasWorldPanel, "Unexpected interactive workspace before the scenario.");
                    break;
                case WorkspaceScenario.Pause:
                case WorkspaceScenario.Settings:
                    RequireCaptured(workspacePause!);
                    string composer = workspacePause!.SingleComposer.DialogName;
                    Require((workspaceStage == WorkspaceScenario.Pause) == (composer == "escapemenu"),
                        "Unexpected active composer on the stock Pause host: " + composer);
                    detail = composer;
                    break;
                case WorkspaceScenario.Inventory:
                    RequireCaptured(workspaceInventory!);
                    Require(!MenuPanels.IsWorldDialog(workspacePause!), "Closed Pause still owns the workspace.");
                    break;
                case WorkspaceScenario.Chest:
                    if (workspaceChestUnavailable != null) break;
                    var world = HeadlessGameBindings.CurrentRunningClient()!;
                    workspaceChest = scenarioGui!.LoadedGuis(world)!.FirstOrDefault(dialog => dialog.IsOpened() &&
                        dialog.GetType().Name == "GuiDialogBlockEntityInventory");
                    if (workspaceChest == null || !MenuPanels.IsWorldDialog(workspaceChest))
                    {
                        if (++workspaceChestWait < 120) return;
                        workspaceChestUnavailable = "Stock chest interaction did not surface a captured container dialog.";
                        break;
                    }
                    RequireCaptured(workspaceInventory!);
                    detail = workspaceChest.GetType().Name;
                    break;
                case WorkspaceScenario.Map:
                    RequireCaptured(workspaceMap!.worldMapDlg);
                    detail = MapElement().ZoomLevel;
                    break;
                case WorkspaceScenario.MapZoom:
                    RequireCaptured(workspaceMap!.worldMapDlg);
                    Require(workspaceMapZoom.After > workspaceMapZoom.Before, "Simulated stick did not reach the stock Map wheel handler.");
                    var renderedMap = MapElement();
                    detail = new
                    {
                        before = workspaceMapZoom.Before, afterInput = workspaceMapZoom.After,
                        afterRender = renderedMap.ZoomLevel, sameMapElement = ReferenceEquals(wheelTarget, renderedMap)
                    };
                    break;
                case WorkspaceScenario.Closed:
                    Require(!MenuPanels.HasWorldPanel, "Workspace remained after the last interactive dialog closed.");
                    break;
            }
            workspaceChecks.Add(new
            {
                scenario = workspaceStage.ToString(),
                status = workspaceStage == WorkspaceScenario.Chest && workspaceChestUnavailable != null ? "blocked" : "pass",
                detail = workspaceStage == WorkspaceScenario.Chest ? workspaceChestUnavailable ?? detail : detail
            });
            workspaceStageStarted = false;
            if (++workspaceStage == WorkspaceScenario.Done) FinishDialogWorkspaceScenario(null);
        }
        catch (Exception error) { FinishDialogWorkspaceScenario(error); }
    }

    private void RequireCaptured(GuiDialog dialog) =>
        Require(dialog.IsOpened() && MenuPanels.HasWorldPanel && MenuPanels.IsWorldDialog(dialog),
            "Stock dialog not captured: " + dialog.GetType().Name);

    private GuiElementMap MapElement() => workspaceMap!.worldMapDlg.SingleComposer.GetElement("mapElem") as GuiElementMap
        ?? throw new InvalidOperationException("Stock map element is absent.");

    private static bool TryOpenNearbyChest(ClientMain world)
    {
        var player = world.player;
        var position = player.Entity.Pos.AsBlockPos;
        double closest = 16;
        BlockPos? target = null;
        for (int x = -4; x <= 4; x++)
        for (int y = -3; y <= 3; y++)
        for (int z = -4; z <= 4; z++)
        {
            int distance = x * x + y * y + z * z;
            if (distance >= closest) continue;
            var pos = position.AddCopy(x, y, z);
            Block block = world.BlockAccessor.GetBlock(pos);
            if (block.Code.Domain != "game" || !(block.Code.Path == "chest" ||
                block.Code.Path.StartsWith("chest-", StringComparison.Ordinal) ||
                block.Code.Path.StartsWith("labeledchest", StringComparison.Ordinal)) ||
                world.BlockAccessor.GetBlockEntity(pos) == null) continue;
            (closest, target) = (distance, pos);
        }
        if (target == null) return false;
        var server = Performance.WorldgenPipeline.IntegratedServer
            ?? throw new InvalidOperationException("The disposable world's server is unavailable.");
        long entity = player.Entity.EntityId;
        var chestCode = world.BlockAccessor.GetBlock(target).Code;
        server.EnqueueMainThreadTask(() =>
        {
            IWorldAccessor serverWorld = server;
            var serverPlayer = serverWorld.AllOnlinePlayers.SingleOrDefault(p => p.Entity.EntityId == entity);
            if (serverPlayer == null || serverWorld.BlockAccessor.GetBlock(target).Code != chestCode)
                return;
            var selection = new BlockSelection { Position = target, Face = BlockFacing.UP, HitPosition = new Vec3d(.5, .5, .5) };
            serverWorld.BlockAccessor.GetBlock(target).OnBlockInteractStart(serverWorld, serverPlayer, selection);
        });
        return true;
    }

    private void FinishDialogWorkspaceScenario(Exception? error, bool requestExit = true)
    {
        headlessDone = true;
        string path = Path.Combine(HeadlessHarnessOptions.FrameDirectory!, "dialog-workspace-result.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            pass = error == null && workspaceChestUnavailable == null, error = error?.ToString(),
            stage = workspaceStage.ToString(), input = "simulated (not SteamVR bindings or a physical controller)",
            eyeSize = new[] { 3504, 3504 }, checks = workspaceChecks
        }, new JsonSerializerOptions { WriteIndented = true }));
        if (requestExit) Input.RequestWindowExit();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
