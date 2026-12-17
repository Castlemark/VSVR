using System.Diagnostics;
using System.Numerics;
using VulkanStory.Render.Vulkan;
using System.Text.Json;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using VulkanStory.Contracts;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private enum WorkspaceScenario
    {
        World, Character, CharacterClose, RowPair, RowLookAside, RowTriple, RowFour, WideRowLeft, WideRowRight,
        RowClose, RowResize, ClearRow, SlideSingle, SlideOpen, SlideMoving, SlideInterrupt, SlideSettled,
        CallbackReady, CallbackOpen, SlideClear,
        DepthFixture, DepthFixtureHover, DepthFixturePress, DepthFixtureRelease, DepthDisabled, DepthClipped, DepthClipVisible,
        DepthCustom, DepthReplacePress, DepthReplace, DepthReplaceRelease, DepthPause, DepthCovered,
        DepthPauseHover, DepthPausePress, DepthPauseRelease, DepthClear,
        StockOpen, StockFlat, StockSwitchHover, StockSwitchOn, StockSwitchRelease, StockSwitchOff,
        StockScrollHover, StockScrollPress, StockScrollDown, StockScrollUp, StockScrollRelease,
        StockScrollAfterRelease, StockToggleHover, StockTogglePress, StockToggleRelease,
        StockDropdownHover, StockDropdownOpen, StockDropdownAim, StockDropdownSelect, StockDropdownRelease, StockClear,
        Map, MapZoom, MapTab, PrepareMapProspecting, MapProspecting, RestoreMapProspecting, OpenMapPair, MapPair,
        PrepareProspectingPair, ProspectingPair, OpenProspectingRight, OpenProspectingLeft, OpenProspectingTriple,
        PrepareProspectingTriple, ProspectingTriple,
        RestoreProspectingTriple, CloseMap, PrepareInventory, Inventory,
        Chest, BeforeModal, Pause, Settings, PauseSlider, DismissModal, RestoredRow, Take,
        GesturePanel, HoldDuringReflow, InterruptedRelease, FreshPress, ClearGesturePanels,
        MoveToInventory, Retake, Return, OpenFourPanelMap, OpenFourPanelCharacter, PrepareFourPanelProspecting,
        FourPanelProspecting, CloseFourPanelProspecting, RestoreFourPanelProspecting, Restore, Closed, LeavePause, SaveAndLeave, Done,
        MapPan, GameplayHotbar, GameplaySurvivalMeters
    }
    private WorkspaceScenario workspaceStage;
    private static readonly bool workspaceDepthOnly =
        Environment.GetEnvironmentVariable("VULKANSTORY_DIALOG_CONTROL_DEPTH_ONLY") == "1";
    private readonly List<object> workspaceChecks = [];
    private GuiDialog? workspacePause, workspaceInventory, workspaceChest;
    private GuiDialogCharacter? workspaceCharacter;
    private readonly (int Left, int Top, int Right, int Bottom)[] characterEyeBounds = new (int, int, int, int)[2];
    private (int Left, int Top, int Right, int Bottom)[]? preModalEyeBounds;
    private VrMenuPanelGeometry preModalChest;
    private readonly ModalEyeCheck[] modalEyeChecks = new ModalEyeCheck[2];
    private WorldMapManager? workspaceMap;
    private bool workspaceStageStarted;
    private int workspaceStageFrames;
    private int workspaceChestWait;
    private int workspaceTransferWait;
    private DialogWorkspaceChestFixture? fixture;
    private EnumGameMode originalGameMode;
    private ControllerSlotTarget chestSlot, inventorySlot;
    private ControllerSlotTarget returnSlot;
    private int mapZoomFrames;
    private long mapZoomStart;
    private (float Before, float After) workspaceMapZoom;
    private bool mapTabClicked;
    private bool mapProspectingWasEnabled;
    private Vector3 mapProspectingPosition;
    private float? mapProspectingFirstX;
    private float? mapProspectingPreviousX;
    private (float Left, float Map, float Right) prospectingRowStart;
    private static readonly bool MapReliefHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_MAP_RELIEF_HARNESS") == "1";
    private static readonly bool HighResolutionMapMeshHarness = MapReliefHarness &&
        Environment.GetEnvironmentVariable("VULKANSTORY_HIGH_RESOLUTION_MAP_MESH_HARNESS") == "1";
    private static readonly bool CreativeShelfHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_CREATIVE_SHELF_HARNESS") == "1";
    private static readonly bool CharacterPreviewHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_CHARACTER_PREVIEW_HARNESS") == "1";
    private (int Left, int Right)? mapReliefPixels;
    private int mapPanFramesWithoutRelief;
    private GuiElementMap? panMap;
    private readonly List<object> mapPanSamples = [];
    private (double X, double Z)? previousPanView;

    private void AdvanceMapPan(ICoreClientAPI api)
    {
        var map = MapElement();
        int x = (int)(map.Bounds.renderX + map.Bounds.InnerWidth / 2);
        int y = (int)(map.Bounds.renderY + map.Bounds.InnerHeight / 2);
        if (!ReferenceEquals(panMap, map))
        {
            panMap?.OnMouseUp(api, new MouseEvent(x, y, EnumMouseButton.Left, 0));
            panMap = map;
            map.OnMouseDownOnElement(api, new MouseEvent(x, y, EnumMouseButton.Left, 0));
            mapPanOrigin = mapPanSamples.Count;
        }
        int offset = mapPanSamples.Count - mapPanOrigin + 1;
        map.OnMouseMove(api, new MouseEvent(x + offset * 3, y + offset * 2, 3, 2));
        DialogWorkspaceMapTrace.Begin(map);
    }
    private int mapPanOrigin;

    private (int Left, int Right)? MeasureMapRelief(VrMenuPanels.Visuals visuals)
    {
        foreach (var panel in visuals.Panels)
            if (panel.HeightField != null)
                return (Measure(0, panel, visuals.Anchor), Measure(1, panel, visuals.Anchor));
        return null;

        int Measure(int eye, VulkanDevice.MenuSurface surface, (Vector3 Position, Quaternion Heading) anchor)
        {
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                var flat = Read(surface with { HeightField = null });
                var raised = Read(surface);
                int changed = 0;
                for (int i = 0; i < flat.Length; i += 4)
                    if (Math.Abs(flat[i] - raised[i]) > 8 || Math.Abs(flat[i + 1] - raised[i + 1]) > 8 ||
                        Math.Abs(flat[i + 2] - raised[i + 2]) > 8) changed++;
                return changed;
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }

            byte[] Read(VulkanDevice.MenuSurface sample)
            {
                Device.DrawMenuProjection(eye, [sample], Vector4.Zero, anchor);
                return Device.ReadTextureForParity(Device.DefaultColorTextureId)?.Bytes
                    ?? throw new InvalidOperationException("Could not read the projected stock map.");
            }
        }
    }
    private bool prospectingRowObserved;
    private Vector3[] fourPanelStart = [];
    private float fourPanelInventoryTravel;
    private bool fourPanelObserved;
    private (bool Clicked, float Gap) mapPair;

    private void PrepareDialogWorkspaceScenario()
    {
        var world = HeadlessGameBindings.CurrentRunningClient();
        if (headlessDone || workspaceStageStarted || !diagnosticWorldReady ||
            world is not { IsSingleplayer: true, BlocksReceivedAndLoaded: true }) return;
        try
        {
            scenarioGui ??= new();
            workspaceStageStarted = true;
            if (LocomotionHz != 0 || ControllerReplayEnabled || OcclusionHarness) return;
            if (PassiveChatHarness)
            {
                PreparePassiveChatScenario(world);
                return;
            }
            if (MinimapHarness)
            {
                PrepareMinimapScenario(world);
                return;
            }
            if (GameplayCrosshairHarness)
            {
                PrepareCrosshairScenario(world);
                return;
            }
            if (GameplayHudPriorityHarness)
            {
                PrepareHudPriorityScenario(world);
                return;
            }
            if (GameplayHotbarItemDepthHarness)
            {
                workspaceStage = WorkspaceScenario.GameplayHotbar;
                PrepareGameplayHotbarItemDepthScenario(world);
                return;
            }
            if (GameplaySurvivalMeterHarness)
            {
                workspaceStage = WorkspaceScenario.GameplaySurvivalMeters;
                PrepareGameplaySurvivalMeterScenario(world);
                return;
            }
            if (GameplayHotbarHarness)
            {
                workspaceStage = WorkspaceScenario.GameplayHotbar;
                PrepareGameplayHotbarScenario(world);
                return;
            }
            if (WorkspaceControlDepthScenario)
            {
                PrepareWorkspaceControlDepth(world);
                return;
            }
            if (WorkspaceStockMotionScenario)
            {
                PrepareWorkspaceStockMotion(world);
                return;
            }
            switch (workspaceStage)
            {
                case WorkspaceScenario.Character:
                    workspaceCharacter = scenarioGui.LoadedGuis(world)!.OfType<GuiDialogCharacter>().Single();
                    Require(workspaceCharacter.TryOpen(), "Stock Character did not open.");
                    if (CharacterEquipmentHarness)
                        MenuPanels.EquipmentFixtureForHarness = new(workspaceCharacter, world.api.World);
                    break;
                case WorkspaceScenario.CharacterClose:
                    var character = CharacterComposer();
                    var title = AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("interactiveElements")(character)
                        .Values.OfType<GuiElementDialogTitleBar>().Single();
                    var close = AccessTools.FieldRefAccess<GuiElementDialogTitleBar, Rectangled>("closeIconRect")(title);
                    var panel = MenuPanels.DialogWorkspace.GeometryFor(workspaceCharacter!)!.Value;
                    var closePoint = panel.SurfacePoint(
                        (float)(title.Bounds.absX + close.X + close.Width / 2) / panel.Extent.Width,
                        (float)(title.Bounds.absY + close.Y + close.Height / 2) / panel.Extent.Height);
                    MenuPanels.QueueWorkspaceAimClickForHarness(PanelPoint(panel, closePoint));
                    break;
                case WorkspaceScenario.RowPair:
                    OpenRowFixture(world, 0);
                    OpenRowFixture(world, 1);
                    break;
                case WorkspaceScenario.RowLookAside:
                    SetRowHeadYaw(RowYaw);
                    break;
                case WorkspaceScenario.RowTriple:
                    OpenRowFixture(world, 2);
                    break;
                case WorkspaceScenario.RowFour:
                    OpenRowFixture(world, 3);
                    break;
                case WorkspaceScenario.WideRowLeft:
                    rowFixtures[0].ComposeArtwork(700, 125);
                    rowFixtures[1].ComposeArtwork(700, 225);
                    SetRowHeadYaw(RowYaw + .65f);
                    break;
                case WorkspaceScenario.WideRowRight:
                    SetRowHeadYaw(RowYaw - .65f);
                    break;
                case WorkspaceScenario.RowClose:
                    SetRowHeadYaw(RowYaw / 2);
                    Require(rowFixtures[3].TryClose(), "Could not close the newest row fixture.");
                    rowFixtures[0].ComposeArtwork(200, 125);
                    rowFixtures[1].ComposeArtwork(300, 225);
                    break;
                case WorkspaceScenario.RowResize:
                    rowFixtures[2].ComposeArtwork(275, 300);
                    break;
                case WorkspaceScenario.ClearRow:
                case WorkspaceScenario.SlideClear:
                    SetRowHeadYaw(0);
                    ClearRowFixtures(world);
                    break;
                case WorkspaceScenario.SlideSingle:
                    OpenRowFixture(world, 0, withButton: true);
                    break;
                case WorkspaceScenario.SlideOpen:
                    SetRowHeadYaw(-RowYaw);
                    OpenRowFixture(world, 1, withButton: true);
                    // This is the rear button's world position. Red artwork
                    // in front of it must block even though it has no control here.
                    MenuPanels.QueueWorkspaceRaySamplesForHarness(new(-.029f, .069f, -1.037f), 0, 1, 0);
                    break;
                case WorkspaceScenario.SlideMoving:
                    MenuPanels.QueueWorkspaceRaySamplesForHarness(new(.128f, .006f, -.978f), 0, 1, 0);
                    break;
                case WorkspaceScenario.SlideInterrupt:
                    OpenRowFixture(world, 2);
                    break;
                case WorkspaceScenario.CallbackReady:
                    SetRowHeadYaw(0);
                    ClearRowFixtures(world);
                    OpenRowFixture(world, 0, withButton: true);
                    rowFixtures[0].ButtonAction = () => OpenRowFixture(world, 1);
                    break;
                case WorkspaceScenario.CallbackOpen:
                    MenuPanels.QueueWorkspaceControlSampleForHarness(rowFixtures[0], rowFixtures[0].Button, 0, 1, 0);
                    break;
                case WorkspaceScenario.Pause:
                case WorkspaceScenario.LeavePause:
                    workspacePause = FindScenarioPauseMenu(world);
                    Require(workspacePause.TryOpen(), "Stock Pause did not open.");
                    if (workspaceStage == WorkspaceScenario.Pause)
                        MenuPanels.QueueBlockedWorkspaceSlotForHarness(preModalChest, chestSlot);
                    break;
                case WorkspaceScenario.SaveAndLeave:
                    var action = AccessTools.FieldRefAccess<GuiElementTextButton, ActionConsumable>("onClick");
                    var elements = AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("interactiveElements");
                    var button = elements(workspacePause!.SingleComposer).Values
                        .OfType<GuiElementTextButton>().Single(item => action(item)?.Method.Name == "OnLeaveWorld");
                    MenuPanels.QueueWorkspaceClickForHarness(button);
                    break;
                case WorkspaceScenario.Settings:
                    SetRowHeadYaw(.25f); // Settings must retain Pause's original anchor, not follow this turn.
                    var settings = AccessTools.FieldRefAccess<GuiElementTextButton, ActionConsumable>("onClick");
                    var controls = AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("interactiveElements");
                    MenuPanels.QueueWorkspaceClickForHarness(controls(workspacePause!.SingleComposer).Values
                        .OfType<GuiElementTextButton>().Single(item => settings(item)?.Method.Name == "OpenSettingsMenu"));
                    break;
                case WorkspaceScenario.PauseSlider:
                    MenuPanels.StartPauseSliderHarness(workspacePause!);
                    break;
                case WorkspaceScenario.DismissModal:
                    SetRowHeadYaw(.25f);
                    // Press away from all Settings controls, then keep the trigger held while
                    // the stock Pause host closes and the previous row becomes interactive.
                    MenuPanels.SampleWorkspaceRayForHarness(world, new(2, 0, -1), 0, 1);
                    Require(workspacePause!.OnEscapePressed() && !workspacePause.IsOpened(),
                        "The stock Pause host did not close Settings.");
                    MenuPanels.QueueWorkspaceSlotSampleForHarness(workspaceChest!, chestSlot, 1);
                    break;
                case WorkspaceScenario.RestoredRow:
                    SetRowHeadYaw(0);
                    MenuPanels.QueueWorkspaceSlotSampleForHarness(workspaceChest!, chestSlot, 0);
                    break;
                case WorkspaceScenario.Map:
                    workspaceMap = world.api.ModLoader.GetModSystem<WorldMapManager>();
                    workspaceMap.ToggleMap(EnumDialogType.Dialog);
                    break;
                case WorkspaceScenario.Inventory:
                    workspaceInventory = scenarioGui.LoadedGuis(world)!.OfType<GuiDialogInventory>().Single();
                    Require(workspaceInventory.IsOpened() || workspaceInventory.TryOpen(), "Stock Inventory did not open.");
                    break;
                case WorkspaceScenario.PrepareInventory:
                    originalGameMode = world.player.WorldData.CurrentGameMode;
                    fixture = new(world);
                    fixture.PrepareInventory(CreativeShelfHarness);
                    break;
                case WorkspaceScenario.Chest:
                    fixture!.Open();
                    break;
                case WorkspaceScenario.Take:
                    MenuPanels.ClickWorkspaceSlotForHarness(world, workspaceChest!, chestSlot);
                    break;
                case WorkspaceScenario.GesturePanel:
                    OpenRowFixture(world, 0, withButton: true);
                    break;
                case WorkspaceScenario.HoldDuringReflow:
                    MenuPanels.SampleWorkspaceControlForHarness(world, rowFixtures[0], rowFixtures[0].Button, 0, 1);
                    OpenRowFixture(world, 1);
                    MenuPanels.QueueWorkspaceControlSampleForHarness(rowFixtures[0], rowFixtures[0].Button, 1);
                    break;
                case WorkspaceScenario.InterruptedRelease:
                    MenuPanels.QueueWorkspaceControlSampleForHarness(rowFixtures[0], rowFixtures[0].Button, 0);
                    break;
                case WorkspaceScenario.FreshPress:
                    MenuPanels.SampleWorkspaceControlForHarness(world, rowFixtures[0], rowFixtures[0].Button, 0, 1, 0);
                    break;
                case WorkspaceScenario.ClearGesturePanels:
                    ClearRowFixtures(world);
                    break;
                case WorkspaceScenario.Return:
                    var carried = world.player.InventoryManager.MouseItemSlot;
                    var destinations = Targets(workspaceChest!);
                    int destination = destinations.FindIndex(slot =>
                        Slot(slot).Empty && Slot(slot).CanHold(carried) &&
                        HitsSlot(slot, workspaceChest!));
                    Require(destination >= 0, "Stock chest has no visible destination outside the Inventory dialog.");
                    returnSlot = destinations[destination];
                    MenuPanels.ClickWorkspaceSlotForHarness(world, workspaceChest!, returnSlot);
                    break;
                case WorkspaceScenario.MoveToInventory:
                case WorkspaceScenario.Retake:
                    MenuPanels.ClickWorkspaceSlotForHarness(world, workspaceInventory!, inventorySlot);
                    break;
                case WorkspaceScenario.OpenFourPanelMap:
                    workspaceMap!.ToggleMap(EnumDialogType.Dialog);
                    break;
                case WorkspaceScenario.OpenFourPanelCharacter:
                    Require(workspaceCharacter!.TryOpen(), "Stock Character did not open in the four-panel row.");
                    break;
                case WorkspaceScenario.PrepareFourPanelProspecting:
                    if (MapProspectingEnabled()) QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.FourPanelProspecting:
                    fourPanelStart = FourPanelPositions();
                    fourPanelObserved = false;
                    QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.CloseFourPanelProspecting:
                    fourPanelObserved = false;
                    QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.RestoreFourPanelProspecting:
                    if (MapProspectingEnabled() != mapProspectingWasEnabled) QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.Restore:
                    if (!DialogWorkspaceHarness.InventoryShelf && !CreativeShelfHarness)
                    {
                        workspaceMap!.ToggleMap(EnumDialogType.Dialog);
                        workspaceCharacter!.TryClose();
                    }
                    workspaceChest?.TryClose();
                    workspaceInventory!.TryClose();
                    fixture!.Restore();
                    fixture = null;
                    break;
                case WorkspaceScenario.MapZoom:
                    var map = MapElement();
                    workspaceMapZoom.Before = map.ZoomLevel;
                    MenuPanels.ScrollDialogWorkspaceForHarness(world, map);
                    workspaceMapZoom.After = map.ZoomLevel;
                    mapZoomStart = Stopwatch.GetTimestamp();
                    break;
                case WorkspaceScenario.MapPan:
                    DialogWorkspaceMapTrace.Install();
                    AdvanceMapPan(world.api);
                    break;
                case WorkspaceScenario.MapTab:
                    mapTabClicked = ClickMapTab(world);
                    break;
                case WorkspaceScenario.PrepareMapProspecting:
                    mapProspectingWasEnabled = MapProspectingEnabled();
                    if (mapProspectingWasEnabled) QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.MapProspecting:
                    mapProspectingPosition = MapBodyPosition();
                    QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.RestoreMapProspecting:
                    if (MapProspectingEnabled() != mapProspectingWasEnabled) QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.OpenMapPair:
                    workspaceMap!.ToggleMap(EnumDialogType.Dialog);
                    Require(workspaceCharacter!.TryOpen(), "Stock Character did not reopen beside Map.");
                    workspaceMap.ToggleMap(EnumDialogType.Dialog);
                    break;
                case WorkspaceScenario.MapPair:
                    var tabs = MapTabs();
                    var mapPanel = MenuPanels.DialogWorkspace.GeometryFor(workspaceMap!.worldMapDlg)!.Value;
                    var characterPanel = MenuPanels.DialogWorkspace.GeometryFor(workspaceCharacter!)!.Value;
                    float characterRight = RasterX(characterPanel, CharacterBounds().Right);
                    mapPair = (ClickMapTab(world), RasterX(mapPanel, tabs.Bounds.absX) - characterRight);
                    break;
                case WorkspaceScenario.PrepareProspectingPair:
                case WorkspaceScenario.PrepareProspectingTriple:
                    if (MapProspectingEnabled()) QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.ProspectingPair:
                case WorkspaceScenario.ProspectingTriple:
                    prospectingRowStart = ProspectingRowPositions();
                    prospectingRowObserved = false;
                    QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.OpenProspectingRight:
                    workspaceMap!.ToggleMap(EnumDialogType.Dialog);
                    workspaceCharacter!.TryClose();
                    OpenRowFixture(world, 0);
                    break;
                case WorkspaceScenario.OpenProspectingLeft:
                    Require(workspaceCharacter!.TryOpen(), "Stock Character did not reopen for the Prospecting trio.");
                    break;
                case WorkspaceScenario.OpenProspectingTriple:
                    workspaceMap!.ToggleMap(EnumDialogType.Dialog);
                    break;
                case WorkspaceScenario.RestoreProspectingTriple:
                    if (MapProspectingEnabled() != mapProspectingWasEnabled) QueueProspectingTabClick();
                    break;
                case WorkspaceScenario.CloseMap:
                    workspaceMap!.ToggleMap(EnumDialogType.Dialog);
                    workspaceCharacter!.TryClose();
                    ClearRowFixtures(world);
                    break;
            }
        }
        catch (Exception error) { FinishDialogWorkspaceScenario(error); }
    }

    private void ObservePreparedDialog(VrMenuPanels.Visuals visuals, bool probeAnchoredMap)
    {
        if (WorkspaceControlDepthScenario || WorkspaceStockMotionScenario)
            MenuPanels.RecordWorldControlDepth(visuals, workspaceStage is
                WorkspaceScenario.DepthFixtureHover or WorkspaceScenario.DepthFixturePress, WorkspaceStockMotionScenario);
        RecordInventoryShelf(visuals);
        RecordCharacterEquipment(visuals);
        if (CreativeShelfHarness && workspaceStage == WorkspaceScenario.Inventory && inventoryShelfEvidence == null &&
            workspaceInventory is { } inventory)
            foreach (var section in inventory.Composers.Values)
                if (section.GetElement("slotgrid") is GuiElementItemSlotGridBase { InsideClipBounds: not null } grid &&
                    MenuPanels.MeasureInventoryShelf(visuals, inventory, grid) is { } evidence)
                {
                    inventoryShelfEvidence = evidence;
                    stereoItemPixels = MenuPanels.MeasureStereoItemPixels(inventory, grid);
                    break;
                }
        if (MapReliefHarness && workspaceStage == WorkspaceScenario.Map && mapReliefPixels == null)
        {
            Require(MenuPanels.HasMapAnnotationsForHarness(visuals.Panels),
                "The stock player marker and coordinate tooltip were not separated from the terrain.");
            mapReliefPixels = MeasureMapRelief(visuals);
        }
        if (probeAnchoredMap && visuals.MapReferenceMesh != 0) MeasureMapPanDepth(visuals);
    }

    private bool TryComposeScenarioEye(int eye)
    {
        if (!OcclusionHarness || !workspaceStageStarted || headlessDone) return false;
        ObserveOcclusionEye(eye);
        return true;
    }

    private void ObserveComposedWorldEye(int eye, HudFixture fixture, HudProbe probe)
    {
        if (eye == 0 && FlightHarness) ObservePitchConsumers();
        if (fixture.Enabled) RecordHudPriorityProbe(eye, probe);
        CapturePassiveChatEye(eye);
        RecordMinimapEye(eye);
        if (GameplayCrosshairHarness) CaptureCrosshairScenarioEye(eye);
    }

    private void ObserveDialogWorkspaceScenario()
    {
        if (headlessDone || !workspaceStageStarted) return;
        try
        {
            if (OcclusionHarness)
            {
                if (occlusionStep < OcclusionEdges.Length) return;
                Require(!occlusionFailed, "Unexpected per-eye pixel coverage.");
                workspaceStage = WorkspaceScenario.Done;
                FinishDialogWorkspaceScenario(null);
                return;
            }
            if (ControllerReplayEnabled)
            {
                ObserveControllerReplay();
                return;
            }
            if (LocomotionHz != 0)
            {
                ObserveLocomotionReplay();
                return;
            }
            if (PassiveChatHarness)
            {
                ObservePassiveChatScenario();
                return;
            }
            if (MinimapHarness)
            {
                ObserveMinimapScenario();
                return;
            }
            if (GameplayCrosshairHarness)
            {
                ObserveCrosshairScenario();
                return;
            }
            if (GameplayHudPriorityHarness)
            {
                ObserveHudPriorityScenario();
                return;
            }
            if (workspaceStage == WorkspaceScenario.SaveAndLeave)
            {
                if (!frontEndSubmittedThisFrame || platform.IsServerRunning ||
                    ClientProgram.screenManager is not { } manager || ActiveScreen(manager) is not { ShowMainMenu: true }) return;
                Require(!MenuPanels.HasWorldPanel, "The old world still owns the Dialog Workspace.");
                workspaceChecks.Add(new { scenario = workspaceStage.ToString(), status = "pass", detail = "Returned to the main menu after stock Save & Leave through the simulated pointer." });
                workspaceStage = WorkspaceScenario.Done;
                FinishDialogWorkspaceScenario(null);
                return;
            }
            if (!worldPairComposedThisFrame || !diagnosticWorldReady) return;
            Require(Device.OpenXr is SimulatedXrRuntime xr && xr.EyeExtent(0) == (3504, 3504) &&
                xr.EyeExtent(1) == (3504, 3504), "Expected two simulated 3504x3504 eye images.");
            object? detail = null;
            workspaceStageFrames++;
            if (WorkspaceControlDepthScenario) detail = ObserveWorkspaceControlDepth();
            if (WorkspaceStockMotionScenario) detail = ObserveWorkspaceStockMotion();
            switch (workspaceStage)
            {
                case WorkspaceScenario.GameplaySurvivalMeters:
                    detail = ObserveGameplaySurvivalMeterScenario();
                    if (detail == null) return;
                    break;
                case WorkspaceScenario.GameplayHotbar:
                    detail = GameplayHotbarItemDepthHarness
                        ? ObserveGameplayHotbarItemDepthScenario() : ObserveGameplayHotbarScenario();
                    if (detail == null) return;
                    break;
                case WorkspaceScenario.World:
                    Require(!MenuPanels.HasWorldPanel, "Unexpected interactive workspace before the scenario.");
                    break;
                case WorkspaceScenario.Character:
                    RequireCaptured(workspaceCharacter!);
                    if (CharacterEquipmentHarness)
                    {
                        detail = ObserveCharacterEquipment();
                        if (detail == null) return;
                        break;
                    }
                    if (CharacterPreviewHarness)
                    {
                        int previewPixels = MenuPanels.MeasureStereoPreviewPixels(workspaceCharacter!);
                        Require(previewPixels >= 16, "Stock character preview lacked distinct per-eye model pixels.");
                        detail = new { previewPixels };
                        break;
                    }
                    CaptureWorkspaceDiagnostic(CharacterComposer());
                    detail = VerifyCenteredCharacterEyes();
                    break;
                case WorkspaceScenario.CharacterClose:
                    if (workspaceCharacter!.IsOpened() && ++workspaceTransferWait < 15) return;
                    Require(!workspaceCharacter.IsOpened() && !MenuPanels.HasWorldPanel,
                        "A ray aimed at the centered Character close control did not close the stock dialog.");
                    workspaceTransferWait = 0;
                    break;
                case WorkspaceScenario.RowPair:
                    detail = VerifyRowEyes([1, 0]);
                    break;
                case WorkspaceScenario.RowLookAside:
                    detail = VerifyRowEyes([1, 0]);
                    break;
                case WorkspaceScenario.RowTriple:
                case WorkspaceScenario.RowClose:
                case WorkspaceScenario.RowResize:
                    if (workspaceStageFrames < 4) return;
                    detail = VerifyRowEyes([1, 2, 0], RowYaw,
                        resized: workspaceStage == WorkspaceScenario.RowResize);
                    break;
                case WorkspaceScenario.RowFour:
                    if (workspaceStageFrames < 4) return;
                    detail = VerifyRowEyes([1, 3, 2, 0], RowYaw);
                    break;
                case WorkspaceScenario.WideRowLeft:
                    if (workspaceStageFrames < 4) return;
                    detail = VerifyRowEyes([1], RowYaw, wideEnd: true);
                    break;
                case WorkspaceScenario.WideRowRight:
                    detail = VerifyRowEyes([0], RowYaw, wideEnd: true);
                    break;
                case WorkspaceScenario.ClearRow:
                case WorkspaceScenario.SlideClear:
                    Require(!MenuPanels.HasWorldPanel, "Fixture row remained after close.");
                    break;
                case WorkspaceScenario.SlideSingle:
                case WorkspaceScenario.CallbackReady:
                    detail = VerifyRowEyes([0]);
                    break;
                case WorkspaceScenario.SlideOpen:
                case WorkspaceScenario.SlideMoving:
                case WorkspaceScenario.SlideInterrupt:
                    detail = VerifySlideEyes(workspaceStage);
                    break;
                case WorkspaceScenario.SlideSettled:
                    if (workspaceStageFrames < 3) return;
                    detail = VerifyRowEyes([1, 2, 0], -RowYaw);
                    break;
                case WorkspaceScenario.CallbackOpen:
                    Require(rowFixtures.Count == 2 && rowFixtures[0].Clicks == 1,
                        "The pre-render click did not open exactly one panel.");
                    for (int eye = 0; eye < 2; eye++)
                        Require(rowPixels[eye, 1].Left < rowPixels[eye, 1].Right,
                            $"The panel opened by a stock click was not visible in eye {eye} that frame.");
                    break;
                case WorkspaceScenario.Pause:
                case WorkspaceScenario.Settings:
                case WorkspaceScenario.LeavePause:
                    RequireCaptured(workspacePause!);
                    string composer = workspacePause!.SingleComposer.DialogName;
                    if (workspaceStage == WorkspaceScenario.Settings && composer == "escapemenu" &&
                        ++workspaceTransferWait < 15) return;
                    Require((workspaceStage != WorkspaceScenario.Settings) == (composer == "escapemenu"),
                        "Unexpected active composer on the stock Pause host: " + composer);
                    workspaceTransferWait = 0;
                    if (workspaceStage is WorkspaceScenario.Pause or WorkspaceScenario.Settings)
                    {
                        foreach (var check in modalEyeChecks)
                            Require(check.visible > 1000 && check.visible > check.expected / 2 &&
                                check.unexpectedArtwork < 12,
                                $"{workspaceStage} eye {check.eye}: expected only centered modal artwork; " +
                                $"{check.visible}/{check.expected} visible samples, " +
                                $"{check.unexpectedArtwork} unexpected outside artwork samples. " +
                                $"Actual pose: {MenuPanels.DialogWorkspace.GeometryFor(workspacePause!)?.Anchor}.");
                        Require(MenuPanels.WorkspaceCaptureCountForHarness == 1 &&
                            workspaceInventory!.IsOpened() && workspaceChest!.IsOpened(),
                            "Pause/Settings did not isolate the still-open stock row.");
                        CaptureWorkspaceDiagnostic(workspacePause!.SingleComposer);
                        if (workspaceStage == WorkspaceScenario.Pause)
                        {
                            var modalWorld = HeadlessGameBindings.CurrentRunningClient()!;
                            Require(fixture!.IsFixture(Slot(chestSlot)) && modalWorld.player.InventoryManager.MouseItemSlot.Empty,
                                "A Menu Pointer click at the hidden chest reached its stock slot.");
                        }
                    }
                    detail = IsModalArtworkCapture ? new { composer, eyes = modalEyeChecks.ToArray() } : composer;
                    break;
                case WorkspaceScenario.Inventory:
                    RequireCaptured(workspaceInventory!);
                    if (CreativeShelfHarness)
                        detail = RequireCreativeShelfEvidence();
                    break;
                case WorkspaceScenario.BeforeModal:
                    RequireCaptured(workspaceInventory!);
                    RequireCaptured(workspaceChest!);
                    preModalChest = MenuPanels.DialogWorkspace.GeometryFor(workspaceChest!)!.Value;
                    preModalEyeBounds = characterEyeBounds.ToArray();
                    break;
                case WorkspaceScenario.DismissModal:
                case WorkspaceScenario.RestoredRow:
                    RequireCaptured(workspaceInventory!);
                    RequireCaptured(workspaceChest!);
                    Require(!workspacePause!.IsOpened() && MenuPanels.WorkspaceCaptureCountForHarness == 2,
                        "The stock Inventory/chest row did not return after dismissing Settings.");
                    if (workspaceStage == WorkspaceScenario.RestoredRow)
                    {
                        VerifyRestoredRowEyes();
                        Require(fixture!.IsFixture(Slot(chestSlot)) &&
                            HeadlessGameBindings.CurrentRunningClient()!.player.InventoryManager.MouseItemSlot.Empty,
                            "A held press clicked through to the restored chest.");
                    }
                    break;
                case WorkspaceScenario.PauseSlider:
                    if (!MenuPanels.PauseSliderDone) return;
                    MenuPanels.RestorePauseSliderHarness();
                    detail = MenuPanels.PauseSliderChecks;
                    break;
                case WorkspaceScenario.PrepareInventory:
                    var mode = HeadlessGameBindings.CurrentRunningClient()!.player.WorldData.CurrentGameMode;
                    if (CreativeShelfHarness ? mode != EnumGameMode.Creative :
                        mode is not (EnumGameMode.Survival or EnumGameMode.Guest)) return;
                    break;
                case WorkspaceScenario.Chest:
                    var world = HeadlessGameBindings.CurrentRunningClient()!;
                    workspaceChest = scenarioGui!.LoadedGuis(world)!.OfType<GuiDialogBlockEntityInventory>()
                        .SingleOrDefault(dialog => dialog.IsOpened());
                    if (workspaceChest == null || !MenuPanels.IsWorldDialog(workspaceChest))
                    {
                        if (++workspaceChestWait < 120) return;
                        throw new InvalidOperationException("Stock chest interaction did not surface a captured container dialog.");
                    }
                    if (workspaceStageFrames < 4) return;
                    RequireCaptured(workspaceInventory!);
                    chestSlot = Targets(workspaceChest).Single(slot => fixture!.IsFixture(Slot(slot)));
                    var destinations = Targets(workspaceInventory!);
                    int destinationIndex = destinations.FindIndex(slot =>
                        Slot(slot).Empty && Slot(slot).CanHold(Slot(chestSlot)) &&
                        (!WorkspaceInventoryShelfScenario || MenuPanels.HasInventoryShelf(workspaceInventory!, slot.Grid)) &&
                        HitsSlot(slot, workspaceInventory!));
                    Require(destinationIndex >= 0, "Stock Inventory has no suitable empty slot: " +
                        world.player.WorldData.CurrentGameMode + ", " +
                        string.Join(", ", workspaceInventory!.Composers.Values.Select(composer => composer.DialogName)) + ": " +
                        string.Join(", ", destinations.GroupBy(x => (Slot(x).GetType().Name, Slot(x).Empty))
                            .Select(group => $"{group.Key}={group.Count()}")));
                    inventorySlot = destinations[destinationIndex];
                    Require(world.player.InventoryManager.MouseItemSlot.Empty, "Mouse inventory slot was not empty at fixture start.");
                    detail = workspaceChest.GetType().Name;
                    break;
                case WorkspaceScenario.Take:
                case WorkspaceScenario.Retake:
                case WorkspaceScenario.MoveToInventory:
                case WorkspaceScenario.Return:
                    RequireCaptured(workspaceChest!);
                    RequireCaptured(workspaceInventory!);
                    ItemSlot mouse = HeadlessGameBindings.CurrentRunningClient()!.player.InventoryManager.MouseItemSlot;
                    bool transferred = workspaceStage switch
                    {
                        WorkspaceScenario.Take or WorkspaceScenario.Retake =>
                            fixture!.IsFixture(mouse) && Slot(chestSlot).Empty && Slot(inventorySlot).Empty,
                        WorkspaceScenario.MoveToInventory =>
                            mouse.Empty && Slot(chestSlot).Empty && fixture!.IsFixture(Slot(inventorySlot)),
                        _ => mouse.Empty && Slot(inventorySlot).Empty && fixture!.IsFixture(Slot(returnSlot)) &&
                            fixture.IsReturnedOnServer(returnSlot.SlotId)
                    };
                    if (!transferred && ++workspaceTransferWait < 120) return;
                    Require(transferred, $"Stock Menu Pointer transfer did not complete: {workspaceStage}. " +
                        $"Chest={Slot(workspaceStage == WorkspaceScenario.Return ? returnSlot : chestSlot).StackSize}, " +
                        $"Inventory={Slot(inventorySlot).StackSize}, Mouse={mouse.StackSize}, " +
                        $"Tagged mouse={fixture!.IsFixture(mouse)}.");
                    workspaceTransferWait = 0;
                    detail = new { chest = Slot(workspaceStage == WorkspaceScenario.Return ? returnSlot : chestSlot).StackSize,
                        inventory = Slot(inventorySlot).StackSize, carried = mouse.StackSize,
                        serverReturnVerified = workspaceStage == WorkspaceScenario.Return ? true : (bool?)null,
                        shelf = RequireInventoryShelfEvidence() };
                    break;
                case WorkspaceScenario.HoldDuringReflow:
                case WorkspaceScenario.InterruptedRelease:
                case WorkspaceScenario.FreshPress:
                case WorkspaceScenario.GesturePanel:
                    int expectedClicks = workspaceStage == WorkspaceScenario.FreshPress ? 1 : 0;
                    Require(rowFixtures[0].Clicks == expectedClicks && rowFixtures.Skip(1).All(dialog => dialog.Clicks == 0),
                        $"Wrong stock button activation after {workspaceStage}.");
                    Require(fixture!.IsFixture(HeadlessGameBindings.CurrentRunningClient()!.player.InventoryManager.MouseItemSlot),
                        $"The carried item was lost during {workspaceStage}.");
                    detail = new { clicks = rowFixtures[0].Clicks, itemRetained = true };
                    break;
                case WorkspaceScenario.ClearGesturePanels:
                    if (workspaceStageFrames < 4) return;
                    break;
                case WorkspaceScenario.OpenFourPanelMap:
                case WorkspaceScenario.OpenFourPanelCharacter:
                    if (workspaceStageFrames < 15) return;
                    break;
                case WorkspaceScenario.PrepareFourPanelProspecting:
                    if (workspaceStageFrames < 15) return;
                    Require(!MapProspectingEnabled(), "Prospecting must be disabled before the four-panel test.");
                    break;
                case WorkspaceScenario.FourPanelProspecting:
                case WorkspaceScenario.CloseFourPanelProspecting:
                    bool expanding = workspaceStage == WorkspaceScenario.FourPanelProspecting;
                    if (workspaceStageFrames == 1 && MapProspectingEnabled() != expanding) return;
                    Require(MapProspectingEnabled() == expanding, "Prospecting did not toggle in the four-panel row.");
                    var fourPositions = FourPanelPositions();
                    for (int i = 0; i < 3; i++)
                        Require(Vector3.Distance(fourPositions[i], fourPanelStart[i]) < .002f,
                            $"Panel {i} moved during four-panel Prospecting reflow: {fourPositions[i] - fourPanelStart[i]}.");
                    var inventoryDelta = fourPositions[3] - fourPanelStart[3];
                    float expectedStart = expanding ? 0 : fourPanelInventoryTravel;
                    if (!fourPanelObserved)
                        Require(Math.Abs(inventoryDelta.X - expectedStart) < .002f, "Inventory jumped at the start of the slide.");
                    fourPanelObserved = true;
                    if (workspaceStageFrames < 15) return;
                    Require(expanding ? inventoryDelta.X > .02f : inventoryDelta.Length() < .002f,
                        $"Inventory did not slide to the expected position: {inventoryDelta}.");
                    if (expanding) fourPanelInventoryTravel = inventoryDelta.X;
                    var dialogRow = MenuPanels.DialogWorkspace.Panels;
                    float characterEdge = RasterX(dialogRow[1].Geometry, dialogRow[1].Bounds.Right);
                    float mapEdge = RasterX(dialogRow[2].Geometry, dialogRow[2].Bounds.Left);
                    float outerGap = RasterX(dialogRow[3].Geometry, dialogRow[3].Bounds.Left) -
                        RasterX(dialogRow[2].Geometry, dialogRow[2].Bounds.Right);
                    Require(Math.Abs(mapEdge - characterEdge - .05f) < .002f &&
                        Math.Abs((mapEdge + characterEdge) / 2) < .002f && Math.Abs(outerGap - .05f) < .002f,
                        "The settled four-panel row did not preserve the centered gap and Inventory spacing.");
                    detail = new { inventoryX = inventoryDelta.X, centerGap = mapEdge - characterEdge, outerGap };
                    break;
                case WorkspaceScenario.RestoreFourPanelProspecting:
                    if (workspaceStageFrames < 4) return;
                    Require(MapProspectingEnabled() == mapProspectingWasEnabled, "Prospecting tab state was not restored.");
                    break;
                case WorkspaceScenario.Restore:
                    if (HeadlessGameBindings.CurrentRunningClient()!.player.WorldData.CurrentGameMode != originalGameMode)
                        return;
                    Require(!MenuPanels.HasWorldPanel, "Fixture dialogs remained open after restoration.");
                    detail = "Original empty block location and game mode restored.";
                    break;
                case WorkspaceScenario.Map:
                    RequireCaptured(workspaceMap!.worldMapDlg);
                    if (MapReliefHarness && mapReliefPixels == null && workspaceStageFrames < 15)
                        return;
                    if (MapReliefHarness)
                        Require(mapReliefPixels is { Left: > 64, Right: > 64 }, "Map height did not change both projected eyes.");
                    detail = MapElement().ZoomLevel;
                    break;
                case WorkspaceScenario.MapZoom:
                    RequireCaptured(workspaceMap!.worldMapDlg);
                    Require(workspaceMapZoom.After > workspaceMapZoom.Before, "Simulated stick did not reach the stock Map wheel handler.");
                    var renderedMap = MapElement();
                    Require(renderedMap.ZoomLevel == workspaceMapZoom.After, "Stock Map zoom was reset during stereo rendering.");
                    if (++mapZoomFrames < 15 || Stopwatch.GetElapsedTime(mapZoomStart).TotalMilliseconds < 150)
                        return; // Span stock Map's deferred 100 ms recompose tick.
                    detail = new
                    {
                        before = workspaceMapZoom.Before, afterInput = workspaceMapZoom.After,
                        afterRender = renderedMap.ZoomLevel, renderedFrames = mapZoomFrames
                    };
                    break;
                case WorkspaceScenario.MapPan:
                    RequireCaptured(workspaceMap!.worldMapDlg);
                    if (pendingMapDepthFrame == null && ++mapPanFramesWithoutRelief <= 12)
                        return;
                    var panClient = HeadlessGameBindings.CurrentRunningClient()
                        ?? throw new InvalidOperationException("The map pan lost its client.");
                    var trace = DialogWorkspaceMapTrace.Finish(MenuPanels.DialogWorkspace.Extent);
                    var currentView = (trace.X, trace.Z);
                    Require(previousPanView != currentView, "[DEBUG-map-pan] Drag did not move the terrain view.");
                    previousPanView = currentView;
                    Require(trace.WorldError < .001 && trace.PixelError < .01 && trace.SameEyes,
                        $"[DEBUG-map-pan] Misaligned sample {mapPanSamples.Count + 1}: world error {trace.WorldError:G6} blocks, " +
                        $"rectangle error {trace.PixelError:G6} pixels, shared eye inputs {trace.SameEyes}.");
                    mapDepthPairs.Add(pendingMapDepthFrame
                        ?? throw new InvalidOperationException("The scripted pan frame is missing its paired depth samples."));
                    pendingMapDepthFrame = null;
                    mapPanSamples.Add(new { trace.X, trace.Z, trace.WorldError, trace.PixelError, SharedEyeInputs = trace.SameEyes });
                    if (mapPanSamples.Count < 12)
                    {
                        AdvanceMapPan(panClient.api);
                        return;
                    }
                    panMap!.OnMouseUp(panClient.api, new MouseEvent(0, 0, EnumMouseButton.Left, 0));
                    Require(mapDepthPairs.Count == mapPanSamples.Count, "A scripted pan frame is missing its paired depth samples.");
                    detail = new { alignment = mapPanSamples, depth = SummarizeMapPanDepth() };
                    break;
                case WorkspaceScenario.MapTab:
                    detail = new { clicked = mapTabClicked };
                    break;
                case WorkspaceScenario.PrepareMapProspecting:
                    if (workspaceStageFrames < 15) return;
                    Require(!MapProspectingEnabled(), "Prospecting must be disabled before the click.");
                    break;
                case WorkspaceScenario.MapProspecting:
                    if (workspaceStageFrames == 1 && !MapProspectingEnabled()) return;
                    Require(MapProspectingEnabled(), "The stock Prospecting tab did not show its submenu.");
                    float travelX = MapBodyPosition().X - mapProspectingPosition.X;
                    mapProspectingFirstX ??= travelX;
                    Require(mapProspectingPreviousX is not { } previous || travelX <= previous + .002f,
                        "The lone Map reversed direction during the Prospecting slide.");
                    mapProspectingPreviousX = travelX;
                    if (workspaceStageFrames < 15) return;
                    Require(Math.Abs(mapProspectingFirstX.Value) < .002f && travelX < -.02f,
                        $"Expected the lone Map to slide left without jumping; first={mapProspectingFirstX:F3} m, settled={travelX:F3} m.");
                    detail = new { first = mapProspectingFirstX, settled = travelX };
                    break;
                case WorkspaceScenario.RestoreMapProspecting:
                    if (workspaceStageFrames < 4) return;
                    Require(MapProspectingEnabled() == mapProspectingWasEnabled, "Prospecting tab state was not restored.");
                    break;
                case WorkspaceScenario.OpenMapPair:
                    if (workspaceStageFrames < 15) return;
                    RequireCaptured(workspaceCharacter!);
                    RequireCaptured(workspaceMap!.worldMapDlg);
                    break;
                case WorkspaceScenario.MapPair:
                    Require(mapTabClicked && mapPair.Clicked && mapPair.Gap >= .045f,
                        $"Stock Map tab: alone clicked={mapTabClicked}; beside Character clicked={mapPair.Clicked}, " +
                        $"tab bounds gap={mapPair.Gap:F3} m (expected at least 0.045 m).");
                    detail = new { clicked = mapPair.Clicked, gap = mapPair.Gap };
                    break;
                case WorkspaceScenario.OpenProspectingTriple:
                    if (workspaceStageFrames < 15) return;
                    RequireCaptured(rowFixtures[0]);
                    break;
                case WorkspaceScenario.PrepareProspectingPair:
                case WorkspaceScenario.PrepareProspectingTriple:
                    if (workspaceStageFrames < 15) return;
                    Require(!MapProspectingEnabled(), "Prospecting must be disabled before the row test.");
                    break;
                case WorkspaceScenario.ProspectingPair:
                case WorkspaceScenario.ProspectingTriple:
                    if (workspaceStageFrames == 1 && !MapProspectingEnabled()) return;
                    Require(MapProspectingEnabled(), "The stock Prospecting submenu did not open.");
                    var positions = ProspectingRowPositions();
                    var start = prospectingRowStart;
                    var (left, middle, right) = (positions.Left - start.Left, positions.Map - start.Map, positions.Right - start.Right);
                    if (!prospectingRowObserved || workspaceStage == WorkspaceScenario.ProspectingPair)
                        Require(Math.Abs(left) < .002f && Math.Abs(middle) < .002f && Math.Abs(right) < .002f,
                            $"Unexpected horizontal jump: left={left:F3} m, Map={middle:F3} m, right={right:F3} m.");
                    prospectingRowObserved = true;
                    if (workspaceStageFrames < 15) return;
                    if (workspaceStage == WorkspaceScenario.ProspectingTriple)
                        Require(left < -.02f && middle < -.02f && right > .02f,
                            $"Expected left and Map to slide left and the right panel right: {left:F3}, {middle:F3}, {right:F3} m.");
                    detail = new { left, middle, right };
                    break;
                case WorkspaceScenario.RestoreProspectingTriple:
                    if (workspaceStageFrames < 4) return;
                    Require(MapProspectingEnabled() == mapProspectingWasEnabled, "Prospecting tab state was not restored.");
                    break;
                case WorkspaceScenario.CloseMap:
                case WorkspaceScenario.Closed:
                    Require(!MenuPanels.HasWorldPanel, "Workspace remained after the last interactive dialog closed.");
                    break;
            }
            workspaceChecks.Add(new
            {
                scenario = workspaceStage.ToString(),
                status = "pass", detail
            });
            workspaceStageStarted = false;
            workspaceStageFrames = 0;
            inventoryShelfEvidence = null;
            workspaceStage = (DialogWorkspaceHarness.InventoryShelf, workspaceDepthOnly, workspaceStage) switch
            {
                (_, _, WorkspaceScenario.World) when MapReliefHarness => WorkspaceScenario.Map,
                (_, _, WorkspaceScenario.GameplaySurvivalMeters) => WorkspaceScenario.Done,
                (_, _, WorkspaceScenario.GameplayHotbar) => WorkspaceScenario.Done,
                (_, _, WorkspaceScenario.MapZoom) when MapReliefHarness => WorkspaceScenario.MapPan,
                (_, _, WorkspaceScenario.MapPan) => WorkspaceScenario.Done,
                (_, _, WorkspaceScenario.World) when CreativeShelfHarness => WorkspaceScenario.PrepareInventory,
                (_, _, WorkspaceScenario.World) when CharacterPreviewHarness || CharacterEquipmentHarness => WorkspaceScenario.Character,
                (_, _, WorkspaceScenario.Character) when CharacterPreviewHarness || CharacterEquipmentHarness => WorkspaceScenario.Done,
                (_, _, WorkspaceScenario.Inventory) when CreativeShelfHarness => WorkspaceScenario.Restore,
                (_, _, WorkspaceScenario.Restore) when CreativeShelfHarness => WorkspaceScenario.Done,
                (true, _, WorkspaceScenario.World) => WorkspaceScenario.PrepareInventory,
                (true, _, WorkspaceScenario.Chest) => WorkspaceScenario.Take,
                (true, _, WorkspaceScenario.Take) => WorkspaceScenario.MoveToInventory,
                (true, _, WorkspaceScenario.Return) => WorkspaceScenario.Restore,
                (false, true, WorkspaceScenario.World) => WorkspaceScenario.DepthFixture,
                (false, true, WorkspaceScenario.DepthPauseRelease) when VrPauseSliderHarness.Enabled => WorkspaceScenario.PauseSlider,
                (false, true, WorkspaceScenario.PauseSlider) => WorkspaceScenario.DepthClear,
                (false, true, WorkspaceScenario.StockClear) => WorkspaceScenario.LeavePause,
                _ => workspaceStage + 1
            };
            if (workspaceStage == WorkspaceScenario.PauseSlider && !VrPauseSliderHarness.Enabled)
                workspaceStage++;
            if (workspaceStage == WorkspaceScenario.Done) FinishDialogWorkspaceScenario(null);
        }
        catch (Exception error) { FinishDialogWorkspaceScenario(error); }
    }

    private TextureCaptureData? CaptureCharacterEyeBeforePanel() =>
        DialogWorkspaceHarness.Enabled && !headlessDone && workspaceStageStarted &&
            (workspaceStage == WorkspaceScenario.Character && !CharacterEquipmentHarness ||
                workspaceStage is WorkspaceScenario.BeforeModal or WorkspaceScenario.RestoredRow ||
                IsRowCapture || IsModalArtworkCapture)
            ? ReadCharacterEye() : null;

    private TextureCaptureData ReadCharacterEye() =>
        Device.ReadTextureForParity(Device.DefaultColorTextureId)
        ?? throw new InvalidOperationException("Could not read the composited Character eye.");

    private void CaptureCharacterEyeAfterPanel(int eye, TextureCaptureData before)
    {
        var after = ReadCharacterEye();
        if (IsModalArtworkCapture)
        {
            // Settings takes effect on a stock click; do not compare the preceding Pause frames.
            if (workspacePause?.SingleComposer is { } page &&
                ((page.DialogName == "escapemenu") == (workspaceStage == WorkspaceScenario.Pause)))
            {
                modalEyeChecks[eye] = VerifyModalEye(eye, workspacePause, before, after);
            }
            return;
        }
        if (IsRowCapture)
        {
            CaptureRowEye(eye, before, after);
            return;
        }
        int left = after.Width, top = after.Height, right = -1, bottom = -1;
        // Compare the same eye before and after the overlay, avoiding the world
        // and any HUD pixels. Sample on a two-pixel grid at the native eye size.
        byte[] source = before.Bytes!, result = after.Bytes!;
        for (int y = 0; y < after.Height; y += 2)
        for (int x = 0; x < after.Width; x += 2)
        {
            int i = 4 * (y * after.Width + x);
            if (Math.Abs(source[i] - result[i]) <= 8 && Math.Abs(source[i + 1] - result[i + 1]) <= 8 &&
                Math.Abs(source[i + 2] - result[i + 2]) <= 8) continue;
            left = Math.Min(left, x); top = Math.Min(top, y);
            right = Math.Max(right, x); bottom = Math.Max(bottom, y);
        }
        characterEyeBounds[eye] = (left, top, right, bottom);
    }

    private bool IsModalArtworkCapture => workspaceStage is WorkspaceScenario.Pause or WorkspaceScenario.Settings;

    private readonly record struct ModalEyeCheck(int eye, int visible, int expected, int unexpectedArtwork);

    private ModalEyeCheck VerifyModalEye(int eye, GuiDialog dialog, TextureCaptureData before, TextureCaptureData after)
    {
        var sections = dialog.Composers.Values.Where(section => section is { Composed: true, Enabled: true })
            .Select(section => section.Bounds).ToArray();
        float cx = (float)((sections.Min(b => b.absX) + sections.Max(b => b.absX + b.OuterWidth)) / 2);
        float cy = (float)((sections.Min(b => b.absY) + sections.Max(b => b.absY + b.OuterHeight)) / 2);
        // Draw only the stock page into a transparent reference eye. Derive
        // its placement from authored bounds and the known, pre-turn anchor,
        // not from the workspace's actual layout or visibility list.
        var artwork = MenuPanels.CaptureCenteredModalReferenceForHarness(eye, dialog, cx, cy);
        var source = before.Bytes!;
        var result = after.Bytes!;
        var texels = artwork.Bytes!;
        int visible = 0, expected = 0, unexpectedArtwork = 0;
        for (int y = 0; y < after.Height; y += 2)
            for (int x = 0; x < after.Width; x += 2)
            {
                int i = 4 * (y * after.Width + x);
                int alpha = texels[i + 3];
                bool changed = Math.Abs(result[i] - source[i]) > 8 || Math.Abs(result[i + 1] - source[i + 1]) > 8 ||
                    Math.Abs(result[i + 2] - source[i + 2]) > 8;
                if (alpha >= 32)
                {
                    expected++;
                    if (changed) visible++;
                }
                if (changed && alpha == 0) unexpectedArtwork++;
            }
        return new(eye, visible, expected, unexpectedArtwork);
    }

    private void VerifyRestoredRowEyes()
    {
        for (int eye = 0; eye < 2; eye++)
        {
            var before = preModalEyeBounds![eye];
            var after = characterEyeBounds[eye];
            Require(before.Left < before.Right && before.Top < before.Bottom &&
                Math.Abs(before.Left - after.Left) <= 8 && Math.Abs(before.Right - after.Right) <= 8 &&
                Math.Abs(before.Top - after.Top) <= 8 && Math.Abs(before.Bottom - after.Bottom) <= 8,
                $"The restored row moved in eye {eye}: {before} → {after}.");
        }
    }

    private object VerifyCenteredCharacterEyes()
    {
        var stock = CharacterBounds();
        float metresPerPixel = 2.4f / MenuPanels.DialogWorkspace.Extent.Width;
        double width = (stock.Right - stock.Left) * metresPerPixel, height = (stock.Bottom - stock.Top) * metresPerPixel;
        var (canvasWidth, canvasHeight) = MenuPanels.DialogWorkspace.Extent;
        Require(stock.Left >= 0 && stock.Top >= 0 && stock.Right <= canvasWidth && stock.Bottom <= canvasHeight,
            $"Stock Character sections exceed the shared canvas: {stock}.");
        return characterEyeBounds.Select((pixels, eye) =>
        {
            var view = Device.OpenXr!.MenuEye(eye);
            var (w, h) = Device.OpenXr.EyeExtent(eye);
            Require(pixels.Left > 0 && pixels.Right < w - 2 && pixels.Top > 0 && pixels.Bottom < h - 2 &&
                pixels.Left < pixels.Right && pixels.Top < pixels.Bottom, $"Character missing or clipped in eye {eye}: {pixels}.");
            // Recover arc width and height independently from the eye readback.
            double l = Math.Tan(view.AngleLeft), r = Math.Tan(view.AngleRight);
            double b = Math.Tan(view.AngleDown), t = Math.Tan(view.AngleUp);
            (double Arc, double Depth) Edge(int pixel)
            {
                var ray = new Vector3((float)(l + (r - l) * pixel / w), 0, -1);
                double depth = UnitCylinderDistance(view.Position, ray);
                return (Math.Atan2(view.Position.X + ray.X * depth, depth - view.Position.Z), depth);
            }
            var left = Edge(pixels.Left);
            var right = Edge(pixels.Right);
            double depth = Math.Min(left.Depth, right.Depth);
            double cx = (left.Arc + right.Arc) / 2;
            double cy = view.Position.Y + (b + (t - b) * (pixels.Top + pixels.Bottom) / (2 * h)) * depth;
            double drawnWidth = right.Arc - left.Arc;
            double drawnHeight = (t - b) * (pixels.Bottom - pixels.Top) / h * depth;
            // Allow GUI shadows and inset translucent artwork around the authored bounds.
            Require(Math.Abs(cx) < .04 && Math.Abs(cy) < .04 &&
                Math.Abs(drawnWidth - width) < .065 && Math.Abs(drawnHeight - height) < .065,
                $"Character eye {eye} center ({cx:F3}, {cy:F3}), size ({drawnWidth:F3}, {drawnHeight:F3}); expected centered {width:F3} x {height:F3}.");
            return new { eye, cx, cy, drawnWidth, drawnHeight };
        }).ToArray();
    }

    private GuiComposer CharacterComposer() => workspaceCharacter!.Composers["playercharacter"];

    private (double Left, double Top, double Right, double Bottom) CharacterBounds()
    {
        var sections = workspaceCharacter!.Composers.Values.Where(section => section is { Composed: true, Enabled: true })
            .Select(section => section.Bounds).Append(CharacterComposer().GetElement("tabs").Bounds).ToArray();
        return (sections.Min(b => b.absX), sections.Min(b => b.absY),
            sections.Max(b => b.absX + b.OuterWidth), sections.Max(b => b.absY + b.OuterHeight));
    }

    private void CaptureWorkspaceDiagnostic(GuiComposer composer)
    {
        var dialog = workspaceStage == WorkspaceScenario.Character ? (GuiDialog)workspaceCharacter! : workspacePause!;
        var image = Device.ReadTextureForParity(MenuPanels.CapturedDialogTexture(dialog))
            ?? throw new InvalidOperationException("The Dialog Workspace image could not be read.");
        var pixels = image.Bytes ?? throw new InvalidOperationException("Expected a byte color image.");
        var bounds = composer.Bounds;
        var output = Path.Combine(HeadlessHarnessOptions.FrameDirectory!, workspaceStage.ToString());
        File.WriteAllText(output + "-bounds.json", JsonSerializer.Serialize(new
        {
            image.Width, image.Height, bounds.absX, bounds.absY, bounds.OuterWidth, bounds.OuterHeight,
        }));
        for (int i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        WriteHeadlessPng(output + ".png", image.Width, image.Height, pixels, preserveAlpha: true);
        Require(bounds.absX >= 0 && bounds.absY >= 0 &&
            bounds.absX + bounds.OuterWidth <= image.Width && bounds.absY + bounds.OuterHeight <= image.Height,
            $"Stock {workspaceStage} extends past the captured {image.Width}x{image.Height} workspace.");
    }

    private void RequireCaptured(GuiDialog dialog) =>
        Require(dialog.IsOpened() && MenuPanels.HasWorldPanel && MenuPanels.IsWorldDialog(dialog),
            "Stock dialog not captured: " + dialog.GetType().Name);

    private GuiElement MapTabs() => workspaceMap!.worldMapDlg.SingleComposer.GetElement("verticalTabs");

    private GuiComposer ProspectingComposer() => workspaceMap!.worldMapDlg.Composers["worldmap-layer-prospecting"]
        ?? throw new InvalidOperationException("The stock Prospecting submenu is missing.");

    private bool MapProspectingEnabled() => ProspectingComposer().Enabled;

    private Vector3 MapBodyPosition() => MapBoundsPosition(MapElement().Bounds);

    private Vector3[] FourPanelPositions()
    {
        var panels = MenuPanels.DialogWorkspace.Panels;
        GuiDialog[] expected = [workspaceChest!, workspaceCharacter!, workspaceMap!.worldMapDlg, workspaceInventory!];
        Require(panels.Select(panel => panel.Dialog).SequenceEqual(expected),
            "Expected Chest | Character | Map | Inventory; got " +
            string.Join(", ", panels.Select(panel => panel.Dialog.GetType().Name)));
        return panels.Select(panel => new Vector3(RasterX(panel.Geometry, panel.Geometry.Extent.Width / 2.0),
            panel.Geometry.Offset.Y, 0)).ToArray();
    }

    private (float Left, float Map, float Right) ProspectingRowPositions()
    {
        var workspace = MenuPanels.DialogWorkspace;
        var map = workspaceMap!.worldMapDlg;
        var ordered = workspace.Panels;
        Require(ordered.Count == (rowFixtures.Count == 0 ? 2 : 3) &&
            ReferenceEquals(ordered[0].Dialog, workspaceCharacter) && ReferenceEquals(ordered[1].Dialog, map),
            "Expected Character to the left of Map in the Prospecting row; got " +
            string.Join(", ", ordered.Select(panel => panel.Dialog.GetType().Name)));
        float Arc(GuiDialog dialog)
        {
            var geometry = workspace.GeometryFor(dialog)!.Value;
            return RasterX(geometry, geometry.Extent.Width / 2.0);
        }
        return (Arc(workspaceCharacter!), MapBodyPosition().X, rowFixtures.Count == 0 ? 0 : Arc(rowFixtures[0]));
    }

    private Vector3 MapBoundsPosition(ElementBounds bounds)
    {
        var panel = MenuPanels.DialogWorkspace.GeometryFor(workspaceMap!.worldMapDlg)!.Value;
        float arc = RasterX(panel, bounds.absX + bounds.InnerWidth / 2);
        float y = panel.SurfacePoint(.5f, (float)((bounds.absY + bounds.InnerHeight / 2) / panel.Extent.Height)).Y;
        return new(arc, panel.Offset.Y + y, 0);
    }

    private void QueueProspectingTabClick()
    {
        var dialog = workspaceMap!.worldMapDlg;
        var names = AccessTools.Field(typeof(GuiDialogWorldMap), "tabnames").GetValue(dialog);
        Require(names is IEnumerable<string>, "The stock Map tab names are unavailable.");
        int index = ((IEnumerable<string>)names!).ToList().IndexOf("prospecting");
        Require(index >= 0, "The stock Prospecting tab is missing.");
        var bounds = MapTabs().Bounds;
        float scale = RuntimeEnv.GUIScale;
        var panel = MenuPanels.DialogWorkspace.GeometryFor(dialog)!.Value;
        var point = panel.SurfacePoint(
            (float)((bounds.absX + bounds.InnerWidth - 16 * scale) / panel.Extent.Width),
            (float)((bounds.absY + (10 + 30 * index) * scale) / panel.Extent.Height));
        MenuPanels.QueueWorkspaceAimClickForHarness(PanelPoint(panel, point));
    }

    private static Vector3 PanelPoint(VrMenuPanelGeometry panel, Vector3 surfacePoint) =>
        panel.Anchor.Position + Vector3.Transform(surfacePoint + panel.Offset, panel.Anchor.Heading);

    private float RasterX(VrMenuPanelGeometry panel, double x)
    {
        var basis = MenuPanels.DialogWorkspace.ViewGeometry!.Value;
        var point = basis.ToLocal(PanelPoint(panel, panel.SurfacePoint((float)(x / panel.Extent.Width), .5f)));
        return MathF.Atan2(point.X, -point.Z);
    }

    private bool ClickMapTab(ClientMain world)
    {
        var tabs = MapTabs().Bounds;
        // The labels of the stock left-side tabs start at the Map edge.
        Vector2 point = new((float)(tabs.absX + tabs.InnerWidth - 16 * RuntimeEnv.GUIScale),
            (float)(tabs.absY + 10 * RuntimeEnv.GUIScale));
        var layers = workspaceMap!.MapLayers;
        var before = layers.Select(layer => layer.Active).ToArray();
        MenuPanels.ClickWorkspacePointForHarness(world, workspaceMap.worldMapDlg, point);
        bool changed = !layers.Select(layer => layer.Active).SequenceEqual(before);
        if (changed)
        {
            MenuPanels.ClickWorkspacePointForHarness(world, workspaceMap.worldMapDlg, point);
            Require(layers.Select(layer => layer.Active).SequenceEqual(before), "Map tab did not restore its original layers.");
        }
        return changed;
    }

    private GuiElementMap MapElement() => workspaceMap!.worldMapDlg.SingleComposer.GetElement("mapElem") as GuiElementMap
        ?? throw new InvalidOperationException("Stock map element is absent.");

    private static List<ControllerSlotTarget> Targets(GuiDialog dialog) =>
        ControllerGuiTargets.SlotTargets(dialog.Composers.Values.ToArray());

    private static ItemSlot Slot(ControllerSlotTarget target) => target.Grid.renderedSlots[target.SlotId];

    private bool HitsSlot(ControllerSlotTarget slot, GuiDialog owner)
    {
        var (x, y) = ((int)slot.Center.X, (int)slot.Center.Y);
        var (width, height) = MenuPanels.DialogWorkspace.Extent;
        return x >= 0 && x < width && y >= 0 && y < height &&
            slot.Grid.IsPositionInside(x, y) && slot.Grid.Bounds.ParentBounds.PointInside(x, y) &&
            owner.Composers.Values.Any(composer => composer.Bounds.PointInside(x, y));
    }

    private void FinishDialogWorkspaceScenario(Exception? error, bool requestExit = true)
    {
        headlessDone = true;
        if (PassiveChatHarness)
            try { RestorePassiveChatScenario(); }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
        else if (MinimapHarness)
            try { RestoreMinimapScenario(); }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
        if (DialogWorkspaceHarness.DesktopHotbar)
            try { RestoreDesktopHotbarScenario(); }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
        if (GameplayCrosshairHarness)
            try { RestoreCrosshairScenario(); }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
        if (GameplayHudPriorityHarness)
            try { RestoreHudPriorityScenario(); }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
        if (GameplayHotbarItemDepthHarness)
            try { RestoreGameplayHotbarItemDepthScenario(); }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
        if (GameplaySurvivalMeterHarness)
            try { RestoreGameplaySurvivalMeterScenario(); }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
        if (GameplayHotbarHarness)
            try { RestoreGameplayHotbarScenario(); }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
        if (menuPanels != null) menuPanels.EquipmentFixtureForHarness = null;
        if (centeredEquipmentEvidence != null) SetRowHeadYaw(0);
        menuPanels?.RestorePauseSliderHarness();
        if (fixture != null)
        {
            try
            {
                if (workspacePause?.IsOpened() == true) workspacePause.TryClose();
                fixture.Restore();
            }
            catch (Exception cleanup) { error = error == null ? cleanup : new AggregateException(error, cleanup); }
            fixture = null;
        }
        string path = Path.Combine(HeadlessHarnessOptions.FrameDirectory!, "dialog-workspace-result.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            pass = error == null && workspaceStage == WorkspaceScenario.Done, error = error?.ToString(),
            stage = workspaceStage.ToString(),
            input = DialogWorkspaceHarness.DesktopHotbar ? "desktop mouse wheel" : "simulated (not SteamVR bindings or a physical controller)",
            eyeSize = DialogWorkspaceHarness.DesktopHotbar ? null : new[] { 3504, 3504 }, checks = workspaceChecks
        }, new JsonSerializerOptions { WriteIndented = true }));
        if (requestExit) Input.RequestWindowExit();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

}
