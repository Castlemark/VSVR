using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool MinimapHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_MINIMAP_HARNESS") == "1";
    private enum MinimapStep
    {
        Center, Hotbar, BeforeFirstGlance, FirstGlance, Holding, BeforeExpiry, Leaving, Expired, BriefGlance, BriefHold, BeforeMapOnly, MapOnlyGlance, BeforeFallback, Fallback, Overlap, PointerSetup, Pointer, TurnHead, TurnCharacter,
        DepthBaseline, DepthBacking, Depth, GazeBoundaryMiss, GazeBoundaryHit, ReliefFlat, ReliefLow, ReliefHigh, ReliefMissing, ReliefMixed, ReliefPannedFlat, ReliefPannedHigh,
        FullMapOpening, FullMap, ReturnHidden, ReturnGlance, UnmarkedHidden, UnmarkedMap, StockOff, FullMapWhileOff, ReturnOff,
        SettingEnabledWhileOpen, SettingDisabledWhileOpen, BeforePause, Pause, Settings, Leave, Menu
    }
    private const string MinimapSetting = "showMinimapHud";
    private Dictionary<string, bool>? minimapOriginallyMissingSetting;

    private readonly record struct MinimapMarker(int Count, float X, float Y, float Strength);
    private readonly MinimapMarker[] minimapEyes = new MinimapMarker[2];
    private readonly MinimapMarker[] fullMapEyes = new MinimapMarker[2];
    private readonly int[] minimapArtworkPixels = new int[2], minimapHotbarPixels = new int[2];
    private readonly Vector2[] minimapAim = new Vector2[2], minimapAimBaseline = new Vector2[2];
    private readonly int[] minimapBackingBaseline = new int[2];
    private readonly List<float[]> minimapFadeSamples = [];
    private MinimapMarker[] minimapDepthBaseline = [];
    private MinimapMarker[] minimapReference = [];
    private readonly float[] minimapCenterX = new float[2], minimapReferenceCenterX = new float[2];
    private VrMenuPanelGeometry? minimapScenarioFace;
    private float minimapOriginalYaw;
    private const float StackViewPitch = -.54f;
    private MinimapMarker[] minimapOverlapReference = [];
    private readonly MinimapMarker[] minimapPauseReference = new MinimapMarker[2];
    private readonly List<float[]> minimapPauseSamples = [];
    private readonly TextureCaptureData?[] minimapLoading = new TextureCaptureData?[2];
    private readonly Dictionary<int, uint>?[] unmarkedMinimapArtwork = new Dictionary<int, uint>?[2];
    private readonly MinimapTransitionSample[] unmarkedMinimapControl = new MinimapTransitionSample[2];
    private MinimapOverlapDialog? minimapOverlap;
    private MinimapStep minimapStep;
    private int minimapFrames, minimapMarkerTexture, fullMapMarkerTexture, minimapLevelTexture;
    private (float Before, float After) promotedMapZoom;
    private ClientMain? minimapWorld;
    private WorldMapManager? minimapManager;
    private bool minimapOriginallyOpen, minimapOriginalSetting, minimapHadSetting;
    private GuiElementMap? minimapMarkedElement;
    private List<MapLayer>? minimapOriginalLayers;
    private SimulatedXrRuntime MinimapRuntime => (SimulatedXrRuntime)Device.OpenXr!;

    private void PrepareMinimapScenario(ClientMain world)
    {
        minimapWorld = world;
        minimapOriginalYaw = world.mouseYaw;
        world.mouseYaw = 0;
        minimapManager = world.api.ModLoader.GetModSystem<WorldMapManager>();
        minimapOriginallyOpen = OpenScenarioMap()?.DialogType == EnumDialogType.HUD;
        var settings = world.api.Settings.Bool;
        minimapHadSetting = settings.Exists(MinimapSetting);
        minimapOriginalSetting = settings[MinimapSetting];
        if (!minimapOriginallyOpen) minimapManager.ToggleMap(EnumDialogType.HUD);
        minimapMarkerTexture = CreateMapMarker(0xffff00ff);
        fullMapMarkerTexture = CreateMapMarker(0xff00ff00);
        minimapLevelTexture = CreateMapMarker(0xffffff00);
        MarkScenarioMap();
        MinimapRuntime.SimulatedFrameInterval = .025f;
        SetMinimapHead();
        MinimapRuntime.SimulatedGazeDirection = -Vector3.UnitZ;
    }

    private unsafe int CreateMapMarker(uint pixel) =>
        Device.CreateTexture2DRaw(1, 1, 0x1908, (nint)(&pixel), 4, false);

    private GuiDialogWorldMap? OpenScenarioMap() =>
        minimapWorld!.api.OpenedGuis.OfType<GuiDialogWorldMap>().FirstOrDefault(d => d.IsOpened());

    private void MarkScenarioMap()
    {
        DetachMinimapMarker();
        var dialog = OpenScenarioMap();
        minimapMarkedElement = dialog?.SingleComposer.GetElement("mapElem") as GuiElementMap
            ?? throw new InvalidOperationException("The stock map did not open.");
        // Use the stock viewport's render loop, without mutating the manager's worker-thread layer list.
        minimapOriginalLayers = minimapMarkedElement.mapLayers;
        bool full = dialog!.DialogType == EnumDialogType.Dialog;
        minimapMarkedElement.mapLayers = [.. minimapOriginalLayers,
            new MinimapMarkerLayer(minimapWorld!.api, minimapManager!,
                full ? fullMapMarkerTexture : minimapMarkerTexture, full, this)];
    }

    private void DetachMinimapMarker()
    {
        if (minimapMarkedElement != null) minimapMarkedElement.mapLayers = minimapOriginalLayers!;
        minimapMarkedElement = null;
        minimapOriginalLayers = null;
    }

    private int MinimapSampleFrame => minimapStep switch
    {
        MinimapStep.FirstGlance => 4,
        MinimapStep.BriefGlance => 1,
        MinimapStep.Pause or MinimapStep.Settings => 4,
        MinimapStep.BriefHold => 4,
        MinimapStep.BeforeExpiry => 80,
        MinimapStep.Leaving => 7,
        MinimapStep.Expired => 6,
        MinimapStep.BeforeMapOnly => 90,
        MinimapStep.BeforeFirstGlance => 90,
        MinimapStep.BeforeFallback => 90,
        MinimapStep.GazeBoundaryMiss => 90,
        MinimapStep.UnmarkedHidden => 90,
        MinimapStep.ReturnHidden => 90,
        _ => 8
    };

    private void RecordMinimapEye(int eye)
    {
        if (!MinimapHarness || !workspaceStageStarted || headlessDone) return;
        if (MenuPanels.MinimapFaceForHarness is { } face) minimapScenarioFace = face;
        bool referenceFrame = minimapStep == MinimapStep.UnmarkedMap && minimapFrames + 2 == MinimapSampleFrame;
        if (!referenceFrame && !MinimapFadeProbe && !MinimapPauseProbe && minimapFrames + 1 < MinimapSampleFrame) return;
        var image = ReadGameplayHotbarEye(eye);
        var mapWindow = minimapScenarioFace is { } map ? HudScenarioWindow(image, eye, map, padding: MinimapDepthProbe ? .025f : .006f) : default;
        if (referenceFrame)
        {
            unmarkedMinimapArtwork[eye] = SampleUnmarkedMinimap(image,
                minimapScenarioFace is { } reference ? HudScenarioWindow(image, eye, reference, inset: .15f) : default);
            return;
        }
        if (minimapScenarioFace is { } panel)
            minimapCenterX[eye] = ProjectHudScenarioPoint(eye, HudScenarioPoint(panel)).X;
        minimapEyes[eye] = ScanMinimapMarker(image,
            window: IsMinimapReliefStep || MinimapDepthProbe ? null : mapWindow,
            stride: IsMinimapReliefStep ? 1 : 3);
        if (minimapStep == MinimapStep.BeforePause)
            minimapPauseReference[eye] = minimapEyes[eye];
        if (MinimapPauseProbe || minimapStep == MinimapStep.BeforePause)
            minimapEyes[eye] = minimapEyes[eye] with { Strength = PauseMarkerStrength(image, minimapPauseReference[eye]) };
        if (IsMinimapReliefStep) levelMinimapEyes[eye] = ScanMinimapMarker(image, stride: 1, level: true);
        RecordMinimapSeamEye(image, eye);
        if (minimapStep is MinimapStep.FullMap or MinimapStep.FullMapWhileOff)
            fullMapEyes[eye] = ScanMinimapMarker(image, fullMap: true);
        if (MinimapArtworkProbe && !MinimapPauseProbe && minimapStep != MinimapStep.BeforePause)
        {
            int threshold = minimapStep is MinimapStep.BeforeMapOnly or MinimapStep.BeforeFallback ? 0 : 8;
            var mapArtwork = minimapScenarioFace is { } mapFace && !MinimapDepthProbe
                ? HudScenarioWindow(image, eye, mapFace, inset: .24f) : mapWindow;
            minimapArtworkPixels[eye] = CountAgainstBackdrop(image, mapArtwork, threshold);
            var (hotbar, placement, anchor) = MenuPanels.GameplayHudFaceForHarness();
            if (hotbar.Extent.Width > 0)
            {
                var point = hotbar.ControlPoint(.5f, .5f, VrControlDepth.Flat);
                point = anchor.Position + Vector3.Transform(Vector3.Transform(point, placement), anchor.Heading);
                var center = ProjectHudScenarioPoint(eye, point);
                minimapHotbarPixels[eye] = CountAgainstBackdrop(image, (
                    (int)(Math.Clamp(center.X - .09f, 0, 1) * image.Width),
                    (int)(Math.Clamp(center.Y - .025f, 0, 1) * image.Height),
                    (int)(Math.Clamp(center.X + .09f, 0, 1) * image.Width),
                    (int)(Math.Clamp(center.Y + .025f, 0, 1) * image.Height)), threshold);
            }
            else minimapHotbarPixels[eye] = 0;
        }
        if (minimapStep == MinimapStep.UnmarkedMap)
            unmarkedMinimapControl[eye] = CheckMinimapTransitionEye(image, eye, "visible unmarked minimap", visible: true);
        if (MinimapDepthProbe)
        {
            var (x, y, _) = ExpectedCrosshair(eye, image);
            minimapAim[eye] = FindCrosshair(image, x, y, 5, hostile: false);
        }
    }

    private bool MinimapArtworkProbe => MinimapHarness && workspaceStageStarted && !headlessDone &&
        (MinimapFadeProbe || MinimapDepthProbe || MinimapPauseProbe || minimapStep is MinimapStep.BeforePause or MinimapStep.Holding or MinimapStep.BeforeExpiry or
            MinimapStep.Hotbar or MinimapStep.BeforeMapOnly or MinimapStep.MapOnlyGlance or MinimapStep.BeforeFallback or MinimapStep.UnmarkedHidden or
            MinimapStep.UnmarkedMap or MinimapStep.FullMap or MinimapStep.StockOff or MinimapStep.ReturnOff or
            MinimapStep.SettingEnabledWhileOpen or MinimapStep.SettingDisabledWhileOpen);

    private bool MinimapPauseProbe => minimapStep is MinimapStep.Pause or MinimapStep.Settings;
    private bool MinimapFadeProbe => minimapStep is MinimapStep.FirstGlance or MinimapStep.Leaving or
        MinimapStep.BriefGlance or MinimapStep.BriefHold;
    private bool MinimapDepthProbe => MinimapHarness && minimapStep is
        MinimapStep.DepthBaseline or MinimapStep.DepthBacking or MinimapStep.Depth;

    private static int CountAgainstBackdrop(TextureCaptureData image, (int Left, int Bottom, int Right, int Top) window,
        int threshold)
    {
        var pixels = image.Bytes!;
        int count = 0;
        for (int y = window.Bottom; y < window.Top; y += 3)
        for (int x = window.Left; x < window.Right; x += 3)
        {
            int p = (y * image.Width + x) * 4;
            if (Math.Max(pixels[p], Math.Max(pixels[p + 1], pixels[p + 2])) > threshold) count++;
        }
        return count;
    }

    private void CaptureMinimapLoadingEye(int eye)
    {
        if (!workspaceStageStarted && !headlessDone && minimapLoading[eye] == null)
            minimapLoading[eye] = ReadGameplayHotbarEye(eye);
    }

    private static Dictionary<int, uint> SampleUnmarkedMinimap(TextureCaptureData image,
        (int Left, int Bottom, int Right, int Top) window)
    {
        var artwork = new Dictionary<int, uint>();
        var bytes = image.Bytes!;
        for (int y = window.Bottom; y < window.Top; y += 3)
        for (int x = window.Left; x < window.Right; x += 3)
        {
            int p = (y * image.Width + x) * 4;
            // Use colored stock artwork, not the black fixture backdrop or
            // neutral backing and text also found in the menu.
            int max = Math.Max(bytes[p], Math.Max(bytes[p + 1], bytes[p + 2]));
            int min = Math.Min(bytes[p], Math.Min(bytes[p + 1], bytes[p + 2]));
            if (max >= 40 && max - min >= 24) artwork.Add(p, PackRgb(bytes, p));
        }
        return artwork;
    }

    private sealed record MinimapTransitionSample(int eye, int reference, int matches);

    private MinimapTransitionSample CheckMinimapTransitionEye(TextureCaptureData image, int eye, string where,
        bool visible = false)
    {
        var reference = unmarkedMinimapArtwork[eye] ??
            throw new InvalidOperationException($"No visible unmarked minimap reference for eye {eye}.");
        Require(reference.Count > 100, $"Not enough visible stock minimap artwork for eye {eye}: {reference.Count}.");
        var bytes = image.Bytes!;
        int matches = reference.Count(pair => !RgbChanged(pair.Value, PackRgb(bytes, pair.Key), 12));
        Require(visible ? matches * 4 >= reference.Count * 3 : matches * 20 < reference.Count,
            $"Unexpected stock minimap artwork in {where}, eye {eye}: {matches}/{reference.Count} samples.");
        return new(eye, reference.Count, matches);
    }

    private static float PauseMarkerStrength(TextureCaptureData image, MinimapMarker reference)
    {
        if (reference.Count == 0) return 0;
        var pixels = image.Bytes!;
        int strength = 0;
        // The stock modal can have unrelated color outside the visible map landmark.
        for (int y = Math.Max(0, (int)((reference.Y - .02f) * image.Height)); y < Math.Min(image.Height, (reference.Y + .02f) * image.Height); y++)
        for (int x = Math.Max(0, (int)((reference.X - .02f) * image.Width)); x < Math.Min(image.Width, (reference.X + .02f) * image.Width); x++)
        {
            int p = (y * image.Width + x) * 4;
            if (Math.Abs(pixels[p] - pixels[p + 2]) <= 8)
                strength = Math.Max(strength, Math.Min(pixels[p], pixels[p + 2]) - pixels[p + 1]);
        }
        return strength;
    }

    private static MinimapMarker ScanMinimapMarker(TextureCaptureData image,
        (int Left, int Bottom, int Right, int Top)? window = null,
        bool fullMap = false, int stride = 3, bool level = false)
    {
        var pixels = image.Bytes!;
        int count = 0;
        double xTotal = 0, yTotal = 0;
        float strength = 0;
        var region = window ?? (Left: 0, Bottom: 0, Right: image.Width, Top: image.Height);
        for (int y = region.Bottom; y < region.Top; y += stride)
        for (int x = region.Left; x < region.Right; x += stride)
        {
            int p = (y * image.Width + x) * 4;
            int chroma = level ? Math.Min(pixels[p + 1], pixels[p + 2]) - pixels[p] :
                fullMap ? pixels[p + 1] - Math.Max(pixels[p], pixels[p + 2]) :
                Math.Min(pixels[p], pixels[p + 2]) - pixels[p + 1];
            if (Math.Abs(pixels[level ? p + 1 : p] - pixels[p + 2]) > 50) continue;
            strength = Math.Max(strength, chroma);
            if (chroma < 220) continue;
            xTotal += x;
            yTotal += y;
            count++;
        }
        return count == 0 ? new(0, 0, 0, strength) :
            new(count, (float)(xTotal / count / image.Width), (float)(yTotal / count / image.Height), strength);
    }

    private void ObserveMinimapScenario()
    {
        if (minimapStep == MinimapStep.Menu)
        {
            if (!frontEndSubmittedThisFrame || platform.IsServerRunning ||
                ClientProgram.screenManager is not { } manager || ActiveScreen(manager) is not { ShowMainMenu: true }) return;
            var transition = new MinimapTransitionSample[2];
            for (int eye = 0; eye < 2; eye++)
            {
                Device.SelectOpenXrDefaultFramebuffer(eye);
                try { transition[eye] = CheckMinimapTransitionEye(ReadGameplayHotbarEye(eye), eye, "front end"); }
                finally { Device.SelectOpenXrDefaultFramebuffer(0); }
            }
            workspaceChecks.Add(new { scenario = "GameplayMinimap/Menu", status = "pass", transition });
            workspaceStage = WorkspaceScenario.Done;
            FinishDialogWorkspaceScenario(null);
            return;
        }
        if (!worldPairComposedThisFrame) return;
        // The stock button gesture takes several frames. Observe the first
        // composed stereo pair after the Settings composer replaces Pause.
        if (minimapStep == MinimapStep.Settings && workspacePause!.SingleComposer.DialogName == "escapemenu")
        {
            Require(++minimapFrames < 15, "Nested settings never opened.");
            return;
        }
        if (MinimapPauseProbe)
        {
            float[] samples = minimapEyes.Select(eye => eye.Strength).ToArray();
            Require(samples.All(strength => strength <= 8),
                $"{minimapStep}: residual minimap marker chroma on frame {minimapPauseSamples.Count + 1}: {string.Join(", ", samples)}.");
            minimapPauseSamples.Add(samples);
            if (minimapPauseSamples.Count < MinimapSampleFrame) return;
        }
        if (MinimapFadeProbe) minimapFadeSamples.Add(minimapEyes.Select(eye => eye.Strength).ToArray());
        if (!MinimapPauseProbe && ++minimapFrames < MinimapSampleFrame) return;
        bool visible = MinimapDepthProbe || minimapStep is MinimapStep.Hotbar or MinimapStep.FirstGlance or MinimapStep.Holding or MinimapStep.BeforeExpiry or MinimapStep.Fallback or
            MinimapStep.Overlap or MinimapStep.PointerSetup or MinimapStep.Pointer or MinimapStep.TurnHead or MinimapStep.TurnCharacter or
            MinimapStep.ReturnGlance or MinimapStep.MapOnlyGlance or MinimapStep.BriefHold or MinimapStep.BeforePause or
            MinimapStep.GazeBoundaryHit or MinimapStep.SettingEnabledWhileOpen || IsMinimapReliefStep;
        bool full = minimapStep is MinimapStep.FullMap or MinimapStep.FullMapWhileOff;
        foreach (var marker in minimapEyes)
        {
            Require(visible ? marker.Count > 10 : marker.Count < 4,
                $"{minimapStep}: unexpected stock map marker in a composed eye: {marker}.");
        }
        if (full)
        {
            // The viewport can be offset within the workspace by stock controls. Identify it
            // separately from the passive minimap rather than expecting both eyes in one band.
            for (int eye = 0; eye < 2; eye++)
            {
                var marker = fullMapEyes[eye];
                Require(marker.Count > 10, $"{minimapStep}: full-map viewport missing from the workspace in eye {eye}: {marker}.");
            }
            Require(Math.Abs(fullMapEyes[0].X - fullMapEyes[1].X) > .018f,
                $"{minimapStep}: the composed eyes do not have distinct full-map projections.");
        }
        float? retainedZoom = null;
        if (minimapStep == MinimapStep.FullMap)
        {
            retainedZoom = ((GuiElementMap)OpenScenarioMap()!.SingleComposer.GetElement("mapElem")).ZoomLevel;
            Require(promotedMapZoom.After > promotedMapZoom.Before && retainedZoom == promotedMapZoom.After,
                "The full map did not retain the stock zoom from the Menu Pointer after promotion.");
        }
        if (visible)
            Require(Math.Abs(minimapEyes[0].X - minimapEyes[1].X) > .018f,
                $"{minimapStep}: the composed eyes do not have distinct map projections.");
        if (minimapStep == MinimapStep.BeforePause)
            Require(minimapEyes.All(eye => eye.Strength >= 220), "The Pause probe did not identify both visible minimap markers.");
        bool settingProbe = minimapStep is MinimapStep.SettingEnabledWhileOpen or MinimapStep.SettingDisabledWhileOpen;
        bool settingEnabled = minimapStep == MinimapStep.SettingEnabledWhileOpen;
        if (settingProbe)
        {
            var settings = minimapWorld!.api.Settings.Bool;
            Require(OpenScenarioMap()?.DialogType == EnumDialogType.HUD &&
                settings.Get(MinimapSetting, true) == settingEnabled,
                "The stock setting probe requires the HUD dialog to stay open as its setting changes.");
        }
        if (MinimapArtworkProbe && !full && !MinimapPauseProbe && minimapStep != MinimapStep.BeforePause && !MinimapDepthProbe && !MinimapFadeProbe &&
            minimapStep is not (MinimapStep.Holding or MinimapStep.BeforeExpiry))
            for (int eye = 0; eye < 2; eye++)
            {
                bool showMap = settingEnabled || minimapStep is MinimapStep.Hotbar or MinimapStep.MapOnlyGlance or MinimapStep.UnmarkedMap;
                bool showHotbar = showMap || minimapStep is MinimapStep.StockOff or MinimapStep.ReturnOff or MinimapStep.SettingDisabledWhileOpen;
                Require(showMap ? minimapArtworkPixels[eye] > 100 : minimapArtworkPixels[eye] == 0,
                    $"{minimapStep}: unexpected minimap artwork in eye {eye}: {minimapArtworkPixels[eye]} pixels.");
                Require(showHotbar ? minimapHotbarPixels[eye] > 100 : minimapHotbarPixels[eye] == 0,
                    $"{minimapStep}: unexpected hotbar artwork in eye {eye}: {minimapHotbarPixels[eye]} pixels.");
            }
        if (!ObserveMinimapRelief()) return;
        if (minimapStep == MinimapStep.Holding)
        {
            minimapReference = minimapEyes.ToArray();
            minimapCenterX.CopyTo(minimapReferenceCenterX, 0);
            var face = minimapScenarioFace!.Value;
            var (row, placement, anchor) = MenuPanels.GameplayHudFaceForHarness();
            var rowCenter = anchor.Position + Vector3.Transform(
                Vector3.Transform(row.ControlPoint(.5f, .5f, VrControlDepth.Flat), placement), anchor.Heading);
            Require(Vector3.Dot(Vector3.Transform(Vector3.UnitZ, face.Anchor.Heading), Vector3.UnitY) > .999f &&
                HudScenarioPoint(face).Y < rowCenter.Y,
                "The minimap is not horizontal below the hotbar.");
        }
        if (minimapStep == MinimapStep.Fallback) minimapOverlapReference = minimapEyes.ToArray();
        if (minimapStep == MinimapStep.Overlap)
            for (int eye = 0; eye < 2; eye++)
                Require(minimapEyes[eye].Count < minimapOverlapReference[eye].Count * .85f,
                    $"The foreground dialog did not obscure the minimap in eye {eye}.");
        if (MinimapFadeProbe) CheckMinimapFade();
        if (minimapStep == MinimapStep.BeforeExpiry)
            Require(minimapEyes.All(eye => eye.Strength >= 245), "The minimap dimmed before the two-second hold ended.");
        if (minimapStep == MinimapStep.TurnHead)
            Require(minimapEyes[0].X < minimapReference[0].X - .06f &&
                Math.Abs((minimapEyes[0].X - minimapCenterX[0]) - (minimapReference[0].X - minimapReferenceCenterX[0])) < .025f,
                "The minimap followed the headset instead of the character.");
        if (minimapStep == MinimapStep.TurnCharacter)
            for (int eye = 0; eye < 2; eye++)
            {
                float before = minimapReference[eye].X - minimapReferenceCenterX[eye];
                float after = minimapEyes[eye].X - minimapCenterX[eye];
                Require(Math.Abs(before) > .015f && Math.Abs(after) > .015f && before * after < 0,
                    $"A half-turn of the character did not carry the map landmarks across the panel center in eye {eye}.");
            }
        if (MinimapDepthProbe) CheckMinimapDepth();
        workspaceChecks.Add(new { scenario = $"GameplayMinimap/{minimapStep}", eyes = minimapEyes.ToArray(),
            levelEyes = IsMinimapReliefStep ? levelMinimapEyes.ToArray() : null,
            seamEyes = IsMinimapSeamStep ? seamMinimapEyes.ToArray() : null,
            artwork = MinimapArtworkProbe && !MinimapPauseProbe && minimapStep != MinimapStep.BeforePause ? minimapArtworkPixels.ToArray() : null,
            hotbar = MinimapArtworkProbe && !MinimapPauseProbe && minimapStep != MinimapStep.BeforePause ? minimapHotbarPixels.ToArray() : null,
            hotbarDistanceCm = minimapStep is MinimapStep.Hotbar or MinimapStep.BeforeMapOnly or MinimapStep.MapOnlyGlance
                ? (float?)MenuPanels.DepthSettings.VrHudDistanceCm : null,
            pauseSamples = MinimapPauseProbe ? minimapPauseSamples.ToArray() : null,
            fade = MinimapFadeProbe ? minimapFadeSamples.ToArray() : null,
            aim = MinimapDepthProbe ? minimapAim.Select(p => new { p.X, p.Y }).ToArray() : null,
            fullMapEyes = full ? fullMapEyes.ToArray() : null,
            openHudSetting = settingProbe ? (bool?)settingEnabled : null,
            zoom = retainedZoom is { } zoom ? new { promotedMapZoom.Before, promotedMapZoom.After, Retained = zoom } : null,
            status = "pass" });
        minimapFadeSamples.Clear();
        minimapPauseSamples.Clear();
        minimapFrames = 0;
        var xr = MinimapRuntime;
        switch (minimapStep++)
        {
            case MinimapStep.Center:
                LookAtScenarioHotbar();
                break;
            case MinimapStep.Hotbar:
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.BeforeFirstGlance:
                LookAtScenarioMinimap();
                break;
            case MinimapStep.Holding:
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.ReturnGlance:
                DetachMinimapMarker();
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.UnmarkedHidden:
                LookAtScenarioMinimap();
                break;
            case MinimapStep.UnmarkedMap:
                Require(minimapLoading.All(image => image != null), "No composed loading eyes were observed.");
                var loadingTransition = minimapLoading.Select((image, eye) =>
                    CheckMinimapTransitionEye(image!, eye, "loading")).ToArray();
                workspaceChecks.Add(new { scenario = "GameplayMinimap/Loading", status = "pass", transition = loadingTransition });
                workspaceChecks.Add(new { scenario = "GameplayMinimap/UnmarkedControl", status = "pass",
                    transition = unmarkedMinimapControl.ToArray() });
                Array.Clear(minimapLoading);
                FlipScenarioMap(EnumDialogType.HUD, mark: false);
                LookAtScenarioHotbar();
                break;
            case MinimapStep.Expired:
                LookAtScenarioMinimap();
                break;
            case MinimapStep.BriefGlance:
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.BriefHold:
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.BeforeMapOnly:
                LookAtScenarioMinimap(requireMapOnly: true);
                break;
            case MinimapStep.MapOnlyGlance:
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.BeforeFallback:
                var gaze = LookAtScenarioMinimap(requireMapOnly: true);
                xr.SetHeadPose(default, MathF.Atan2(-gaze.X, -gaze.Z), MathF.Asin(gaze.Y));
                xr.SimulatedGazeDirection = null;
                break;
            case MinimapStep.Fallback:
                minimapOverlap = new(minimapWorld!.api);
                minimapWorld.RegisterDialog(minimapOverlap);
                // The workspace is anchored on open. Place its center on a ray to
                // one landmark, in front of the floor-facing map.
                var target = HudScenarioPoint(minimapScenarioFace!.Value, .64f);
                xr.SetHeadPose(new(target.X * .65f, target.Y * .65f, 1 + target.Z * .65f), 0, StackViewPitch);
                Require(minimapOverlap.TryOpen(), "The unrelated overlap dialog did not open.");
                xr.SetHeadPose(default, 0, MathF.Asin(LookAtScenarioMinimap().Y));
                break;
            case MinimapStep.Overlap:
                xr.SetHeadPose(new(0, -.30f, .32f), 0, StackViewPitch);
                break;
            case MinimapStep.Pointer:
                Require(minimapOverlap!.Clicks == 1, "The passive minimap blocked the Menu Pointer.");
                CloseMinimapOverlap();
                SetMinimapHead(-.20f);
                break;
            case MinimapStep.PointerSetup:
                MenuPanels.QueuePassiveOverlapSampleForHarness(minimapOverlap!, minimapOverlap!.Button, MenuPanels.MinimapFaceForHarness);
                break;
            case MinimapStep.TurnHead:
                minimapWorld!.mouseYaw += MathF.PI;
                SetMinimapHead();
                break;
            case MinimapStep.TurnCharacter:
                minimapWorld!.mouseYaw = 0;
                LookAtScenarioMinimap();
                PrepareCrosshairScenario(minimapWorld!);
                SetMinimapHead();
                break;
            case MinimapStep.Depth:
                RestoreCrosshairScenario();
                LookAtScenarioMinimap(boundary: true);
                break;
            case MinimapStep.GazeBoundaryMiss:
                var face = minimapScenarioFace!.Value;
                xr.SimulatedGazeOrigin = SimulatedHeadCenter() - Vector3.Transform(Vector3.UnitX * .08f, face.Anchor.Heading);
                break;
            case MinimapStep.GazeBoundaryHit:
                xr.SimulatedGazeOrigin = null;
                LookAtScenarioMinimap();
                PrepareMinimapReliefColumns(minimapWorld!.api.World.SeaLevel, minimapWorld.api.World.BlockAccessor.MapSizeY);
                break;
            case MinimapStep.ReliefMixed:
                PanMinimapReliefView();
                break;
            case MinimapStep.ReliefPannedHigh:
                // Open the workspace while looking left, then look forward so the
                // full map cannot obscure the passive minimap's test region.
                xr.SetHeadYaw(.48f);
                FlipScenarioMap(EnumDialogType.Dialog);
                break;
            case MinimapStep.FullMapOpening:
                SetMinimapHead();
                var fullMap = (GuiElementMap)OpenScenarioMap()!.SingleComposer.GetElement("mapElem");
                promotedMapZoom.Before = fullMap.ZoomLevel;
                MenuPanels.ScrollDialogWorkspaceForHarness(minimapWorld!, fullMap);
                promotedMapZoom.After = fullMap.ZoomLevel;
                break;
            case MinimapStep.FullMap:
                FlipScenarioMap(EnumDialogType.Dialog);
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.ReturnHidden:
                LookAtScenarioMinimap();
                break;
            case MinimapStep.StockOff:
                FlipScenarioMap(EnumDialogType.Dialog);
                break;
            case MinimapStep.FullMapWhileOff:
                FlipScenarioMap(EnumDialogType.Dialog, mark: false);
                LookAtScenarioHotbar();
                break;
            case MinimapStep.ReturnOff:
                if (OpenScenarioMap() == null)
                    FlipScenarioMap(EnumDialogType.HUD);
                else
                    MarkScenarioMap();
                if (minimapHadSetting) minimapWorld!.api.Settings.Bool.Set(MinimapSetting, true, false);
                LookAtScenarioHotbar();
                break;
            case MinimapStep.SettingEnabledWhileOpen:
                // Keep the same dialog and gaze; only the stock setting changes.
                var settings = minimapWorld!.api.Settings.Bool;
                // The stock API can set a value but cannot remove an originally absent key.
                if (!minimapHadSetting)
                    minimapOriginallyMissingSetting = AccessTools.Field(settings.GetType(), "values")?.GetValue(settings)
                        as Dictionary<string, bool> ?? throw new InvalidOperationException("Cannot restore absent minimap setting.");
                settings.Set(MinimapSetting, false, false);
                break;
            case MinimapStep.SettingDisabledWhileOpen:
                minimapWorld!.api.Settings.Bool.Set(MinimapSetting, true, false);
                break;
            case MinimapStep.BeforePause:
                OpenHudPriorityPause(minimapWorld!);
                break;
            case MinimapStep.Pause:
                ClickHudPriorityPauseButton("OpenSettingsMenu");
                break;
            case MinimapStep.Settings:
                Require(workspacePause!.SingleComposer.DialogName != "escapemenu", "Nested settings never opened.");
                RestoreMinimapScenario();
                OpenHudPriorityPause(minimapWorld!);
                break;
            case MinimapStep.Leave:
                ClickHudPriorityPauseButton("OnLeaveWorld");
                break;
        }
    }

    private void CheckMinimapFade()
    {
        // Chroma against black can measure a marker too faint for the position detector.
        float[] expected = minimapStep switch
        {
            MinimapStep.FirstGlance => [.25f, .50f, .75f, 1],
            MinimapStep.BriefGlance => [.25f],
            MinimapStep.BriefHold => [.50f, .75f, 1, 1],
            _ => [1, 5f / 6, 4f / 6, .5f, 2f / 6, 1f / 6, 0]
        };
        for (int frame = 0; frame < expected.Length; frame++)
        for (int eye = 0; eye < 2; eye++)
            Require(Math.Abs(minimapFadeSamples[frame][eye] / 255 - expected[frame]) < .10f,
                $"{minimapStep}: unexpected marker chroma in eye {eye}, frame {frame + 1}: " +
                $"{string.Join(", ", minimapFadeSamples.Select(sample => sample[eye]))}.");
    }

    private void CheckMinimapDepth()
    {
        if (minimapStep == MinimapStep.DepthBaseline)
        {
            minimapAim.CopyTo(minimapAimBaseline, 0);
            minimapArtworkPixels.CopyTo(minimapBackingBaseline, 0);
            minimapDepthBaseline = minimapEyes.ToArray();
            return;
        }
        for (int eye = 0; eye < 2; eye++)
        {
            Require(Vector2.Distance(minimapAim[eye], minimapAimBaseline[eye]) < 2,
                $"{minimapStep}: panel depth moved the crosshair in eye {eye}.");
            if (minimapStep == MinimapStep.DepthBacking)
                Require(minimapArtworkPixels[eye] > minimapBackingBaseline[eye] + 30,
                    $"Thickness did not add a visible minimap backing in eye {eye}: " +
                    $"{minimapBackingBaseline[eye]} -> {minimapArtworkPixels[eye]} pixels.");
        }
        if (minimapStep == MinimapStep.Depth)
            Require(Math.Abs((minimapEyes[0].X - minimapEyes[1].X) -
                (minimapDepthBaseline[0].X - minimapDepthBaseline[1].X)) > .002f,
                "Changing shared VR panel protrusion and recession did not change minimap disparity.");
    }

    private void FlipScenarioMap(EnumDialogType type, bool mark = true)
    {
        DetachMinimapMarker();
        minimapManager!.ToggleMap(type);
        if (mark) MarkScenarioMap();
    }

    private void SetMinimapHead(float yaw = 0) => MinimapRuntime.SetHeadPose(default, yaw, StackViewPitch);

    private Vector3 SimulatedHeadCenter() => (MinimapRuntime.MenuEye(0).Position + MinimapRuntime.MenuEye(1).Position) * .5f;

    private void LookAtScenarioHotbar()
    {
        var (panel, placement, anchor) = MenuPanels.GameplayHudFaceForHarness();
        Require(panel.Extent.Width > 0, "No production hotbar face for gaze.");
        var point = Vector3.Transform(panel.ControlPoint(.5f, .5f, VrControlDepth.Flat), placement);
        MinimapRuntime.SimulatedGazeDirection = Vector3.Normalize(Vector3.Transform(point, anchor.Heading));
    }

    private Vector3 LookAtScenarioMinimap(bool boundary = false, bool requireMapOnly = false)
    {
        var panel = minimapScenarioFace ?? throw new InvalidOperationException("No production minimap face for gaze.");
        var point = HudScenarioPoint(panel, boundary ? 1 + .04f / panel.Width : .5f);
        var direction = Vector3.Normalize(point - SimulatedHeadCenter());
        if (requireMapOnly)
        {
            var (hotbar, placement, anchor) = MenuPanels.GameplayHudFaceForHarness();
            Matrix4x4.Invert(placement, out var local);
            var bodyDirection = Vector3.Transform(direction, Quaternion.Inverse(anchor.Heading));
            Require((hotbar with { Offset = default, Width = hotbar.Width + .05f, ExplicitHeight = hotbar.Height + .05f })
                .Hit(Vector3.Transform(Vector3.Zero, local), Vector3.TransformNormal(bodyDirection, local)) == null,
                "Map-only gaze also intersects the hotbar.");
        }
        MinimapRuntime.SimulatedGazeDirection = direction;
        return direction;
    }

    private void ConfigureMinimapScenarioDepth()
    {
        if (!MinimapHarness || !workspaceStageStarted || headlessDone) return;
        bool changed = minimapStep == MinimapStep.Depth;
        var settings = MenuPanels.DepthSettings;
        MenuPanels.DepthSettings = MenuPanels.DepthSettings with
        {
            VrPanelThicknessCm = minimapStep is MinimapStep.DepthBacking or MinimapStep.Depth ? 4 : 0,
            VrHudDistanceCm = StackScenarioDistanceCm,
            VrPanelRaiseCm = changed ? 0 : 4,
            VrPanelRecessCm = changed ? 4 : 0,
            VrMapRelief = minimapStep switch
            {
                MinimapStep.ReliefLow or MinimapStep.ReliefHigh or MinimapStep.ReliefMissing or MinimapStep.ReliefMixed or MinimapStep.ReliefPannedHigh => true,
                MinimapStep.FullMap or MinimapStep.FullMapWhileOff => settings.VrMapRelief,
                _ => false
            },
            VrMapHeightCm = minimapStep switch
            {
                MinimapStep.ReliefLow => 10,
                MinimapStep.ReliefHigh or MinimapStep.ReliefMissing or MinimapStep.ReliefMixed or MinimapStep.ReliefPannedHigh => 40,
                _ => settings.VrMapHeightCm
            }
        };
    }

    private void RestoreMinimapScenario()
    {
        if (crosshairWorld != null) RestoreCrosshairScenario();
        CloseMinimapOverlap();
        DetachMinimapMarker();
        if (minimapWorld is { disposed: false, exitToMainMenu: false } world && minimapManager != null)
        {
            if (workspacePause?.IsOpened() == true) workspacePause.TryClose();
            world.mouseYaw = minimapOriginalYaw;
            if (OpenScenarioMap()?.DialogType == EnumDialogType.Dialog)
                minimapManager.ToggleMap(EnumDialogType.Dialog);
            if ((OpenScenarioMap()?.DialogType == EnumDialogType.HUD) != minimapOriginallyOpen)
                minimapManager.ToggleMap(EnumDialogType.HUD);
            if (minimapHadSetting) world.api.Settings.Bool.Set(MinimapSetting, minimapOriginalSetting, false);
        }
        minimapOriginallyMissingSetting?.Remove(MinimapSetting);
        minimapOriginallyMissingSetting = null;
        if (minimapMarkerTexture != 0)
        {
            Device.DeleteTexture(minimapMarkerTexture);
            minimapMarkerTexture = 0;
        }
        if (fullMapMarkerTexture != 0)
        {
            Device.DeleteTexture(fullMapMarkerTexture);
            fullMapMarkerTexture = 0;
        }
        if (minimapLevelTexture != 0)
        {
            Device.DeleteTexture(minimapLevelTexture);
            minimapLevelTexture = 0;
        }
        if (Device.OpenXr is SimulatedXrRuntime xr)
        {
            xr.SimulatedFrameInterval = null;
            xr.SimulatedGazeDirection = null;
            xr.SimulatedGazeOrigin = null;
            xr.SetHeadYaw(0);
        }
    }

    private void CloseMinimapOverlap()
    {
        if (minimapOverlap is not { } dialog) return;
        minimapOverlap = null;
        if (minimapWorld is not { disposed: false } world) return;
        dialog.TryClose();
        world.UnregisterDialog(dialog);
        dialog.Dispose();
    }

    private sealed class MinimapOverlapDialog(ICoreClientAPI api) : GuiDialog(api)
    {
        public override string ToggleKeyCombinationCode => null!;
        internal int Clicks { get; private set; }
        internal GuiElement Button => SingleComposer.GetElement("overlap");

        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            SingleComposer = capi.Gui.CreateCompo("gameplay-minimap-overlap", ElementBounds.Fixed(245, 180, 95, 140))
                .AddStaticCustomDraw(ElementBounds.Fixed(18, 30, 59, 80), (context, _, bounds) =>
                {
                    context.SetSourceRGB(0, 1, 0);
                    context.Rectangle(bounds.bgDrawX, bounds.bgDrawY, bounds.InnerWidth, bounds.InnerHeight);
                    context.Fill();
                })
                .AddSmallButton("OK", () => { Clicks++; return true; }, ElementBounds.Fixed(15, 52, 65, 36), key: "overlap")
                .Compose();
        }
    }

    private sealed class MinimapMarkerLayer(ICoreClientAPI client, WorldMapManager manager, int texture, bool fullMap,
        GameRenderSession scenario)
        : MapLayer(client, manager)
    {
        public override string Title => "Minimap scenario marker";
        public override string LayerGroupCode => "minimap-scenario";
        public override EnumMapAppSide DataSide => EnumMapAppSide.Client;

        public override void Render(GuiElementMap map, float dt)
        {
            if (!fullMap && scenario.IsMinimapReliefStep)
            {
                scenario.DrawMinimapReliefMarkers(map, ((ICoreClientAPI)api).Render);
                return;
            }
            var bounds = map.Bounds;
            var render = ((ICoreClientAPI)api).Render;
            float y = (float)(bounds.renderY + bounds.InnerHeight * .42);
            float width = (float)(bounds.InnerWidth * .08);
            float height = (float)(bounds.InnerHeight * .08);
            render.Render2DTexture(texture, (float)(bounds.renderX + bounds.InnerWidth * (fullMap ? .46 : .53)),
                y, width, height, 300);
            if (!fullMap)
                render.Render2DTexture(texture, (float)(bounds.renderX + bounds.InnerWidth * .63), y, width, height, 300);
        }
    }
}
