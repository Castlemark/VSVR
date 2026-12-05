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
        Center, Hotbar, FirstGlance, Holding, BeforeExpiry, Leaving, Expired, BriefGlance, BriefHold, BeforeMapOnly, MapOnlyGlance, BeforeFallback, Fallback, Overlap, Pointer, TurnHead,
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
    private static readonly VrMenuPanels.HudLayout MinimapHotbarFixture = new(.74f, .8f, .8f * MathF.Tan(MathF.PI / 9), .8f);
    private MinimapMarker[] minimapReference = [];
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
        MinimapRuntime.SetHeadYaw(0);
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
        MinimapStep.BeforeFallback => 90,
        MinimapStep.GazeBoundaryMiss => 90,
        MinimapStep.UnmarkedHidden => 90,
        _ => 8
    };

    private void RecordMinimapEye(int eye)
    {
        bool referenceFrame = minimapStep == MinimapStep.UnmarkedMap && minimapFrames + 2 == MinimapSampleFrame;
        if (!MinimapHarness || !workspaceStageStarted || headlessDone ||
            (!referenceFrame && !MinimapFadeProbe && !MinimapPauseProbe && minimapFrames + 1 < MinimapSampleFrame)) return;
        var image = ReadGameplayHotbarEye(eye);
        if (referenceFrame)
        {
            unmarkedMinimapArtwork[eye] = SampleUnmarkedMinimap(image);
            return;
        }
        minimapEyes[eye] = ScanMinimapMarker(image,
            fadeProbe: MinimapFadeProbe || minimapStep is MinimapStep.Holding or MinimapStep.BeforeExpiry,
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
            // For a fresh fallback reveal, even faint residual pixels in the
            // minimap area must disappear into the black backdrop first.
            int threshold = minimapStep == MinimapStep.BeforeFallback ? 0 : 8;
            float mapX = eye == 0 ? .86f : .70f;
            if (MinimapGazeIndependenceProbe)
            {
                // The pitched view keeps the map above the stock hotbar in both eyes.
                minimapArtworkPixels[eye] = CountAgainstBackdrop(image, .60f, .60f, 1f, 1f);
                minimapHotbarPixels[eye] = CountAgainstBackdrop(image, .23f, 0, .77f, .42f);
            }
            else
            {
                minimapArtworkPixels[eye] = MinimapDepthProbe || minimapStep == MinimapStep.FullMap
                    ? CountAgainstBackdrop(image, mapX - .04f, .42f, mapX + .12f, .63f, threshold)
                    : CountAgainstBackdrop(image, .65f, .42f, .86f, .58f, threshold);
                minimapHotbarPixels[eye] = CountAgainstBackdrop(image, .30f, .15f, .60f, .38f);
            }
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
    private bool MinimapGazeIndependenceProbe => minimapStep is MinimapStep.Hotbar or MinimapStep.BeforeMapOnly or MinimapStep.MapOnlyGlance;
    private bool MinimapFadeProbe => minimapStep is MinimapStep.FirstGlance or MinimapStep.Leaving or
        MinimapStep.BriefGlance or MinimapStep.BriefHold;
    private bool MinimapDepthProbe => MinimapHarness && minimapStep is
        MinimapStep.DepthBaseline or MinimapStep.DepthBacking or MinimapStep.Depth;

    private static int CountAgainstBackdrop(TextureCaptureData image, float left, float bottom, float right, float top,
        int threshold = 8)
    {
        var pixels = image.Bytes!;
        int count = 0;
        for (int y = (int)(bottom * image.Height); y < top * image.Height; y += 3)
        for (int x = (int)(left * image.Width); x < right * image.Width; x += 3)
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

    private static Dictionary<int, uint> SampleUnmarkedMinimap(TextureCaptureData image)
    {
        var artwork = new Dictionary<int, uint>();
        var bytes = image.Bytes!;
        for (int y = (int)(.42f * image.Height); y < .58f * image.Height; y += 3)
        for (int x = (int)(.65f * image.Width); x < .86f * image.Width; x += 3)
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
        for (int y = (int)((reference.Y - .02f) * image.Height); y < (reference.Y + .02f) * image.Height; y++)
        for (int x = (int)((reference.X - .02f) * image.Width); x < (reference.X + .02f) * image.Width; x++)
        {
            int p = (y * image.Width + x) * 4;
            if (Math.Abs(pixels[p] - pixels[p + 2]) <= 8)
                strength = Math.Max(strength, Math.Min(pixels[p], pixels[p + 2]) - pixels[p + 1]);
        }
        return strength;
    }

    private static MinimapMarker ScanMinimapMarker(TextureCaptureData image, bool fadeProbe = false,
        bool fullMap = false, int stride = 3, bool level = false)
    {
        var pixels = image.Bytes!;
        int count = 0;
        double xTotal = 0, yTotal = 0;
        float strength = 0;
        for (int y = 0; y < image.Height; y += stride)
        for (int x = 0; x < image.Width; x += stride)
        {
            int p = (y * image.Width + x) * 4;
            int chroma = level ? Math.Min(pixels[p + 1], pixels[p + 2]) - pixels[p] :
                fullMap ? pixels[p + 1] - Math.Max(pixels[p], pixels[p + 2]) :
                Math.Min(pixels[p], pixels[p + 2]) - pixels[p + 1];
            if (Math.Abs(pixels[level ? p + 1 : p] - pixels[p + 2]) > 50) continue;
            if (fadeProbe && x > image.Width * .60f && y > image.Height * .48f && y < image.Height * .60f)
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
        if (!worldPairCopiedThisFrame) return;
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
        bool visible = MinimapDepthProbe || minimapStep is MinimapStep.FirstGlance or MinimapStep.Holding or MinimapStep.BeforeExpiry or MinimapStep.Fallback or
            MinimapStep.Overlap or MinimapStep.Pointer or MinimapStep.TurnHead or
            MinimapStep.ReturnGlance or MinimapStep.MapOnlyGlance or MinimapStep.BriefHold or MinimapStep.BeforePause or
            MinimapStep.GazeBoundaryHit or MinimapStep.SettingEnabledWhileOpen || IsMinimapReliefStep;
        bool full = minimapStep is MinimapStep.FullMap or MinimapStep.FullMapWhileOff;
        foreach (var marker in minimapEyes)
        {
            Require(visible ? marker.Count > 10 : marker.Count < 4,
                $"{minimapStep}: unexpected stock map marker in a composed eye: {marker}.");
            if (minimapStep is MinimapStep.Holding or MinimapStep.BeforeExpiry or MinimapStep.Depth or MinimapStep.ReturnGlance)
                Require(marker.X > .60f && marker.X < .92f && marker.Y is > .30f and < .70f,
                    $"{minimapStep}: stock minimap is not off to the right: {marker}.");
        }
        if (full)
        {
            // The viewport can be offset within the workspace by stock controls. Identify it
            // separately from the passive minimap rather than expecting both eyes in one band.
            for (int eye = 0; eye < 2; eye++)
            {
                var marker = fullMapEyes[eye];
                Require(marker.Count > 10 && marker.X < minimapReference[eye].X - .06f,
                    $"{minimapStep}: full-map viewport missing from the workspace in eye {eye}: {marker}; " +
                    $"right-side reference: {minimapReference[eye]}.");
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
        if (MinimapArtworkProbe && !MinimapPauseProbe && minimapStep != MinimapStep.BeforePause && !MinimapDepthProbe && !MinimapFadeProbe &&
            minimapStep is not (MinimapStep.Holding or MinimapStep.BeforeExpiry))
            for (int eye = 0; eye < 2; eye++)
            {
                bool showMap = settingEnabled || minimapStep is MinimapStep.MapOnlyGlance or MinimapStep.UnmarkedMap;
                bool showHotbar = minimapStep == MinimapStep.Hotbar;
                Require(showMap ? minimapArtworkPixels[eye] > 100 : minimapArtworkPixels[eye] == 0,
                    $"{minimapStep}: unexpected minimap artwork in eye {eye}: {minimapArtworkPixels[eye]} pixels.");
                Require(full || (showHotbar ? minimapHotbarPixels[eye] > 100 : minimapHotbarPixels[eye] == 0),
                    $"{minimapStep}: unexpected hotbar artwork in eye {eye}: {minimapHotbarPixels[eye]} pixels.");
            }
        if (!ObserveMinimapRelief()) return;
        if (minimapStep == MinimapStep.Holding) minimapReference = minimapEyes.ToArray();
        if (minimapStep == MinimapStep.Fallback) minimapOverlapReference = minimapEyes.ToArray();
        if (minimapStep is MinimapStep.Overlap or MinimapStep.Pointer)
            for (int eye = 0; eye < 2; eye++)
                Require(minimapEyes[eye].Count < minimapOverlapReference[eye].Count * .85f,
                    $"The foreground dialog did not obscure the minimap in eye {eye}.");
        if (MinimapFadeProbe) CheckMinimapFade();
        if (minimapStep == MinimapStep.BeforeExpiry)
            Require(minimapEyes.All(eye => eye.Strength >= 245), "The minimap dimmed before the two-second hold ended.");
        if (minimapStep == MinimapStep.TurnHead)
            Require(minimapEyes[0].X < minimapReference[0].X - .08f,
                "The minimap followed the headset instead of the character.");
        if (MinimapDepthProbe) CheckMinimapDepth();
        workspaceChecks.Add(new { scenario = $"GameplayMinimap/{minimapStep}", eyes = minimapEyes.ToArray(),
            levelEyes = IsMinimapReliefStep ? levelMinimapEyes.ToArray() : null,
            seamEyes = IsMinimapSeamStep ? seamMinimapEyes.ToArray() : null,
            artwork = MinimapArtworkProbe && !MinimapPauseProbe && minimapStep != MinimapStep.BeforePause ? minimapArtworkPixels.ToArray() : null,
            hotbar = MinimapArtworkProbe && !MinimapPauseProbe && minimapStep != MinimapStep.BeforePause ? minimapHotbarPixels.ToArray() : null,
            hotbarDistanceCm = MinimapGazeIndependenceProbe ? (float?)MenuPanels.DepthSettings.VrHudDistanceCm : null,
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
                FrameMinimapGazeProbe(lookAtHotbar: true);
                break;
            case MinimapStep.Hotbar:
                xr.SetHeadYaw(0);
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.58f, 0, -1));
                break;
            case MinimapStep.Holding:
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.ReturnGlance:
                DetachMinimapMarker();
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.UnmarkedHidden:
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.58f, 0, -1));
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
                break;
            case MinimapStep.Expired:
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.58f, 0, -1));
                break;
            case MinimapStep.BriefGlance:
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case MinimapStep.BriefHold:
                FrameMinimapGazeProbe(lookAtHotbar: false);
                break;
            case MinimapStep.BeforeMapOnly:
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.58f, 0, -1));
                break;
            case MinimapStep.MapOnlyGlance:
                xr.SetHeadYaw(0);
                xr.SimulatedGazeDirection = null;
                break;
            case MinimapStep.BeforeFallback:
                xr.SetHeadYaw(-.52f);
                break;
            case MinimapStep.Fallback:
                minimapOverlap = new(minimapWorld!.api);
                minimapWorld.RegisterDialog(minimapOverlap);
                Require(minimapOverlap.TryOpen(), "The unrelated overlap dialog did not open.");
                break;
            case MinimapStep.Overlap:
                MenuPanels.QueuePassiveOverlapSampleForHarness(minimapOverlap!, minimapOverlap!.Button, MenuPanels.MinimapFaceForHarness);
                break;
            case MinimapStep.Pointer:
                Require(minimapOverlap!.Clicks == 1, "The passive minimap blocked the Menu Pointer.");
                CloseMinimapOverlap();
                xr.SetHeadYaw(-.27f);
                break;
            case MinimapStep.TurnHead:
                xr.SetHeadYaw(0);
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.58f, 0, -1));
                PrepareCrosshairScenario(minimapWorld!);
                break;
            case MinimapStep.Depth:
                RestoreCrosshairScenario();
                // Same direction in both stages. It misses from the headset
                // midpoint but enters the padded left edge from 4 cm right.
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.31f, 0, -1));
                break;
            case MinimapStep.GazeBoundaryMiss:
                xr.SimulatedGazeOrigin = new(.04f, 0, 0);
                break;
            case MinimapStep.GazeBoundaryHit:
                xr.SimulatedGazeOrigin = null;
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.58f, 0, -1));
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
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.58f, 0, -1));
                break;
            case MinimapStep.FullMapOpening:
                xr.SetHeadYaw(0);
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
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.58f, 0, -1));
                break;
            case MinimapStep.StockOff:
                FlipScenarioMap(EnumDialogType.Dialog);
                break;
            case MinimapStep.FullMapWhileOff:
                FlipScenarioMap(EnumDialogType.Dialog, mark: false);
                break;
            case MinimapStep.ReturnOff:
                if (OpenScenarioMap() == null)
                    FlipScenarioMap(EnumDialogType.HUD);
                else
                    MarkScenarioMap();
                if (minimapHadSetting) minimapWorld!.api.Settings.Bool.Set(MinimapSetting, true, false);
                xr.SimulatedGazeDirection = Vector3.Normalize(new(.58f, 0, -1));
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

    private void FrameMinimapGazeProbe(bool lookAtHotbar)
    {
        float distance = MenuPanels.DepthSettings.VrHudDistanceCm * .01f;
        float pitch = -MathF.Atan2(.6491f, distance);
        MinimapRuntime.SetHeadPose(default, 0, pitch * .5f);
        MinimapRuntime.SimulatedGazeDirection = lookAtHotbar
            ? Vector3.Transform(-Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch))
            : -Vector3.UnitZ;
    }

    private void ConfigureMinimapScenarioDepth()
    {
        if (!MinimapHarness || !workspaceStageStarted || headlessDone) return;
        bool changed = minimapStep == MinimapStep.Depth;
        var settings = MenuPanels.DepthSettings;
        MenuPanels.DepthSettings = MenuPanels.DepthSettings with
        {
            VrPanelThicknessCm = minimapStep is MinimapStep.DepthBacking or MinimapStep.Depth ? 4 : 0,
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
            render.Render2DTexture(texture, (float)(bounds.renderX + bounds.InnerWidth * (fullMap ? .46 : .42)),
                y, width, height, 300);
            if (!fullMap)
                render.Render2DTexture(texture, (float)(bounds.renderX + bounds.InnerWidth * .72), y, width, height, 300);
        }
    }
}
