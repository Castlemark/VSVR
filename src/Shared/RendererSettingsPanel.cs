using System.Text.Json;
using System.Text.Json.Nodes;
using Vintagestory.API.Client;

namespace VulkanStory.Settings;

// Shared source linked into the early menu integration and ordinary API-only mod.
/// <summary>Shared renderer settings draft, live preview, Save/Cancel behavior, and page composition for both GUI hosts.</summary>
/// <remarks>Runtime actions are supplied through process callbacks; failed actions remain visible on the current page.</remarks>
internal sealed partial class RendererSettingsPanel
{
    private readonly JsonObject draft;
    private readonly Func<string, string?> save;
    private readonly Func<string, string?> preview;
    private string committed;
    private bool previewApplied;
    private readonly Action<string> notify;
    private readonly Action close;
    private readonly Func<bool>? editingActive;
    private readonly Func<string?> controllerOpened;
    private bool controllerPending;
    private int page;
    internal static readonly string[] PageNames = ["Image", "Generation", "Effects", "Device", "VR", "Performance", "Status"];
    /// <summary>Display name of the currently selected settings page.</summary>
    internal string CurrentPageName => PageNames[page];
    private bool refresh;
    private string? errorMessage;
    /// <summary>Revision incremented whenever a nonnull error is displayed, allowing hosts to reveal it.</summary>
    internal long ErrorRevision { get; private set; }
    /// <summary>Current error block's composed Y position, or null when no error block exists.</summary>
    internal double? ErrorContentY { get; private set; }
    private long nextStatusRefresh;
    private Action? refreshVisibleText;
    private void SelectPage(int index)
    {
        if (index < 0 || index == page || controllerPending) return;
        StopCapture();
        layout = null;
        page = index;
        refresh = true;
    }
    private string availabilityJson = "{}";
    private Dictionary<string, string> unavailable = new();
    private bool availabilityReady;
    private void ReadAvailability()
    {
        string json = RuntimeControl.SettingsAvailability.Read()?.Invoke() ?? "{}";
        availabilityReady = json != "{}";
        if (json == availabilityJson) return;
        availabilityJson = json;
        unavailable = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
        if (CurrentPageName is "Image" or "Generation") refresh = true;
    }
    /// <summary>Creates an editable JSON draft and retains the initial committed state for Cancel restoration.</summary>
    /// <param name="json">Current renderer settings serialized as a JSON object.</param>
    /// <param name="apply">Persists/applies a draft, returning null on success or a visible error message.</param>
    /// <param name="notify">Receives success notifications.</param>
    /// <param name="close">Closes the current settings host after successful Save/Cancel.</param>
    /// <param name="editingActive">Optional guard used by deferred controller-open callbacks.</param>
    /// <param name="controllerOpened">Optional host transition after controller settings open; null uses the close callback.</param>
    internal RendererSettingsPanel(string json, Func<string, string?> apply, Action<string> notify, Action close,
        Func<bool>? editingActive = null, Func<string?>? controllerOpened = null)
    {
        draft = JsonNode.Parse(json) as JsonObject ?? throw new ArgumentException("Renderer settings are unavailable.");
        committed = json;
        preview = RuntimeControl.PreviewSettings.Read()
            ?? (_ => "Live renderer settings are unavailable.");
        save = apply; this.notify = notify; this.close = close;
        this.editingActive = editingActive; this.controllerOpened = controllerOpened ?? (() => { close(); return null; });
    }
    /// <summary>Consumes the refresh flag and updates visible status at most once per second.</summary>
    /// <returns>Whether the host should recompose its content; Image status text may update in place.</returns>
    internal bool TakeRefresh()
    {
        PollLayoutCapture();
        bool value = refresh; refresh = false;
        if (Environment.TickCount64 >= nextStatusRefresh)
        {
            nextStatusRefresh = Environment.TickCount64 + 1000;
            ReadAvailability();
            if (layout != null) ReadVrDevice();
            if (!value && !refresh) refreshVisibleText?.Invoke();
            value |= refresh; refresh = false;
            if (PageNames[page] == "Status") return true;
        }
        return value;
    }
    private bool Save()
    {
        if (layout?.Edit != null)
        {
            ShowError("Apply or discard the current binding before saving.");
            return true;
        }
        string? error = save(draft.ToJsonString());
        if (error != null) { ShowError("Could not save: " + error); return true; }
        committed = draft.ToJsonString(); previewApplied = false;
        notify("VulkanStory settings saved. Options marked restart apply after restarting the game.");
        close(); return true;
    }
    private bool Cancel()
    {
        string? error = EndPreview();
        if (error != null) { ShowError("Could not restore settings: " + error); return true; }
        close(); return true;
    }
    /// <summary>Restores the last committed JSON state when a live preview is active.</summary>
    /// <returns>Null when no restoration is needed or restoration succeeded; otherwise the runtime callback's error.</returns>
    internal string? EndPreview()
    {
        StopCapture();
        if (!previewApplied) return null;
        string? error = preview(committed);
        if (error == null) previewApplied = false;
        return error;
    }
    private void Preview()
    {
        string? error = preview(draft.ToJsonString());
        if (error == null) previewApplied = true;
        if (error != null || errorMessage != null)
            ShowError(error == null ? null : "Could not apply settings: " + error);
    }
    private void ShowError(string? error)
    {
        errorMessage = error;
        if (error != null) ErrorRevision++;
        refresh = true;
    }
    private bool SaveAndOpenController()
    {
        if (controllerPending) return true;
        if (RuntimeControl.ControllerSettingsAfterSave.Read() is not { } request)
        { ShowError("Controller settings are unavailable."); return true; }
        var weak = new WeakReference<RendererSettingsPanel>(this);
        controllerPending = true;
        string? error = request(draft.ToJsonString(),
            () => weak.TryGetTarget(out var panel) && panel.controllerPending && panel.editingActive?.Invoke() != false,
            result =>
            {
                if (!weak.TryGetTarget(out var panel) || !panel.controllerPending || panel.editingActive?.Invoke() == false) return;
                panel.controllerPending = false;
                panel.ShowError(result ?? panel.controllerOpened());
            });
        if (error != null) { controllerPending = false; ShowError(error); }
        else { committed = draft.ToJsonString(); previewApplied = false; }
        refresh = true;
        return true;
    }
    /// <summary>Adds standalone settings content, composes the host, and initializes widgets after composition.</summary>
    internal GuiComposer Compose(GuiComposer composer, Func<bool>? canInteract = null)
    {
        Action initialize = AddContent(composer, 550, out _, embedded: false, canInteract: canInteract);
        GuiComposer result = composer.EndChildElements().Compose();
        initialize();
        return result;
    }
    internal static ElementBounds StockButtonBounds(string label, double x, double y)
    {
        var bounds = ElementBounds.Fixed(x, y, 0, 0);
        CairoFont.ButtonText().AutoBoxSize(label, bounds);
        // AutoBoxSize includes one unit; stock tabs allow fifteen in total.
        return bounds.WithFixedSize(bounds.fixedWidth + 14, 40).WithFixedPadding(0, 3);
    }

    private const string SaveHint = "Save keeps changes. Cancel restores the previous settings.";

    private sealed class ButtonRow(double width, double start, bool small = false)
    {
        private double x;
        internal double Y { get; private set; } = start;
        internal ElementBounds Place(string label)
        {
            var bounds = StockButtonBounds(label, x, Y);
            if (small)
            {
                CairoFont.SmallButtonText().AutoBoxSize(label, bounds);
                bounds.WithFixedSize(bounds.fixedWidth + 18, 30).WithFixedPadding(0, 2);
            }
            if (x != 0 && x + bounds.fixedWidth > width)
            {
                x = 0;
                Y += small ? 40 : 52;
                bounds.WithFixedPosition(x, Y);
            }
            x += bounds.fixedWidth + (small ? 10 : 15);
            return bounds;
        }
    }

    /// <summary>Adds width-adaptive page buttons and returns the height reserved for navigation.</summary>
    internal double AddPageNavigation(GuiComposer composer, double width, double y = 0,
        Func<bool>? canInteract = null, bool secondary = false)
    {
        string[] pages = PageNames;
        var font = secondary ? CairoFont.SmallButtonText() : CairoFont.ButtonText();
        var row = new ButtonRow(width, y, secondary);
        for (int index = 0; index < pages.Length; index++)
        {
            int selected = index;
            var bounds = row.Place(pages[index]);
            string key = "vulkanstory-page-" + pages[index];
            composer.AddToggleButton(pages[index], font, on =>
            {
                if (!on || canInteract?.Invoke() == false || controllerPending || page == selected)
                {
                    composer.GetToggleButton(key).SetValue(page == selected);
                    return;
                }
                composer.GetToggleButton("vulkanstory-page-" + pages[page]).SetValue(false);
                SelectPage(selected);
            }, bounds, key);
            composer.GetToggleButton(key).SetValue(page == selected);
        }
        return row.Y - y + (secondary ? 48 : 58);
    }

    /// <summary>Adds a single-row page selector for standalone hosts with a bounded viewport.</summary>
    internal void AddCompactPageNavigation(GuiComposer composer, double width, Func<bool>? canInteract = null)
    {
        composer.AddDropDown(PageNames, PageNames, page, (value, selected) =>
        {
            if (!selected || canInteract?.Invoke() == false || controllerPending) return;
            int index = Array.IndexOf(PageNames, value);
            SelectPage(index);
        }, ElementBounds.Fixed(0, 0, width, 28), "vulkanstory-pages");
    }
    /// <summary>Adds the selected page to a composer under construction and reports its content extent.</summary>
    /// <param name="composer">Host composer to populate.</param>
    /// <param name="width">Available content width in GUI layout units.</param>
    /// <param name="height">Resulting content height for the host's layout or scroll viewport.</param>
    /// <param name="embedded">Whether to use the embedded Options spacing and adaptive text layout.</param>
    /// <param name="canInteract">Optional current-host guard checked by user callbacks.</param>
    /// <param name="includeFooter">Whether to append Save/Cancel controls.</param>
    /// <param name="includePages">Whether to append page navigation before the content.</param>
    /// <param name="twoColumns">Whether the host can use a two-column layout when wide enough.</param>
    /// <param name="hoverClip">The scroll viewport that limits tooltip activation.</param>
    /// <param name="showSaveHint">Whether to include the ordinary Save/Cancel note in the body.</param>
    /// <param name="viewport">Receives the actual popup controls for hit testing outside the clip.</param>
    /// <returns>Widget initialization callback to invoke after the host composer has been composed.</returns>
    internal Action AddContent(GuiComposer composer, double width, out double height, bool embedded = true,
        Func<bool>? canInteract = null, bool includeFooter = true, bool includePages = true, bool twoColumns = false,
        ElementBounds? hoverClip = null, bool showSaveHint = true, SettingsScrollContent? viewport = null)
    {
        bool Live() => canInteract?.Invoke() != false;
        bool initializing = true;
        bool Editable() => Live() && !controllerPending && !initializing;
        var initialize = new List<Action>();
        ReadAvailability();
        refresh = false;
        refreshVisibleText = null;
        ErrorContentY = null;
        double y = includePages ? AddPageNavigation(composer, width, canInteract: canInteract) : 0;
        double top = y, leftBottom = y;
        bool split = twoColumns && width >= 640;
        const double columnGap = 40;
        double columnWidth = split ? (width - columnGap) / 2 : width;
        double columnX = 0;
        double rowHeight = split ? 42 : embedded ? 60 : 40;
        double labelHeight = embedded ? 46 : 26;
        bool stacked = embedded && !split && width < InlineRowWidth;
        double controlOffset = stacked ? 0 : split ? Math.Min(235, columnWidth * 0.55) : embedded ? columnWidth * 0.55 + 10 : 315;
        double controlWidth = columnWidth - controlOffset;
        double labelWidth = stacked ? columnWidth : controlOffset - RowGap;
        double controlY = y;
        double lastLabelHeight = 0;
        int textSequence = 0;
        void DefinedChoice(string label, string key)
        {
            var values = RendererChoices.Get(key, xess: draft["Upscaler"]?.GetValue<string>() == "xess");
            Choice(label, key, values.Select(item => item.Value).ToArray(), values.Select(item => item.Label).ToArray());
        }
        switch (CurrentPageName)
        {
            case "Image":
                string provider = draft["Upscaler"]?.GetValue<string>() ?? "off";
                Section("Reconstruction");
                DefinedChoice("Upscaler", "Upscaler");
                ImageRow(() =>
                {
                    if (provider == "off") Slider("Render scale (%)", "RenderScale");
                    else DefinedChoice("Quality", "UpscalerQuality");
                });
                ImageRow(() => { if (provider == "dlss") DefinedChoice("DLSS preset", "DlssPreset"); });
                SecondColumn();
                Section("Anti-aliasing and detail");
                Switch("Temporal anti-aliasing", "Taa");
                Slider("TAA sharpness (%)", "TaaSharpness");
                Slider("TAA mip bias", "TaaMipBias");
                ImageRow(() => { if (provider != "off") Slider("Mip adjustment (%)", "UpscalerLodBiasOffset"); });
                y = Math.Max(y, leftBottom);
                columnX = 0;
                columnWidth = width;
                Section("Last rendered frame");
                LiveImageSummary(false);
                Text("Quality sets the internal resolution. Render scale applies on desktop with upscaling off. VR uses the same upscaler and quality, or native resolution if unavailable.",
                    "vulkanstory-image-quality-help");
                break;
            case "Generation":
                DefinedChoice("Frame generation", "FrameGeneration");
                DefinedChoice("Multiplier", "FrameGenerationMultiplier");
                SecondColumn();
                DefinedChoice("Low latency", "LowLatencyMode");
                Switch("Show FPS counter", "ShowFpsCounter");
                Text("Greyed-out choices are unavailable. Multiplier limits update when the selected provider reports its capabilities.");
                Text("With frame generation selected, low latency remains enabled. Boost depends on the provider.");
                break;
            case "Effects":
                DefinedChoice("Ambient occlusion", "AmbientOcclusion");
                DefinedChoice("AO quality", "AmbientOcclusionPreset");
                Switch("Show ambient occlusion", "AmbientOcclusionDebugView");
                SecondColumn();
                Switch("Reduce god-ray sample cost", "GodRaysSampleCap");
                Switch("Handheld shadow tier", "HandheldShadowTier");
                DebugView();
                break;
            case "Device":
                Switch("Enable VulkanStory (restart)", "Enabled");
                Switch("Controllers", "ControllerEnabled");
                Switch("Touch input", "TouchEnabled");
                SecondColumn();
                Switch("Native shaders (restart)", "NativeShaders");
                Switch("Streamline (restart)", "Streamline");
                Text("Controller remapping, gyro and haptics are available from the controller settings panel.");
                const string openController = "Save and open controller settings";
                composer.AddButton(openController, () => Editable() ? SaveAndOpenController() : true,
                    StockButtonBounds(openController, columnX, y));
                y += 52;
                break;
            case "VR":
                if (layout != null)
                {
                    y = ComposeLayout(layout, composer, width, y, Editable, viewport);
                    break;
                }
                const string layouts = "Controller Layouts";
                composer.AddButton(layouts, () =>
                {
                    if (Editable()) OpenLayouts();
                    return true;
                }, StockButtonBounds(layouts, columnX, y), key: "vulkanstory-vr-layouts");
                y += 52;
                Section("VR reconstruction");
                LiveImageSummary(true);
                composer.AddButton("Image settings", () =>
                {
                    if (Editable()) SelectPage(Array.IndexOf(PageNames, "Image"));
                    return true;
                }, StockButtonBounds("Image settings", columnX, y), key: "vulkanstory-open-image");
                y += 52;
                Section("Headset");
                Text("Restart the game to apply these three settings.", "vulkanstory-vr-restart");
                Switch("Enable VR", "OpenXr",
                    "Render in your OpenXR headset. Connect the headset before restarting the game.");
                Switch("Submit reprojection data", "OpenXrSubmitReprojectionData",
                    "Helps keep the world stable between frames by sending depth and movement data when supported. May increase GPU usage. Does not change frame rate settings.");
                Switch("Foveated rendering", "OpenXrFoveation",
                    "Shade less detail away from where you look. Uses the center of each eye view when eye tracking is unavailable.");
                Section("Live adjustments");
                Switch("VR motion prediction", "VrMotionPrediction",
                    "Time movement and gamepad turning to the next headset frame to reduce jitter. You may see small corrections when stopping. Head tracking is unchanged.");
                Switch("Reduce peripheral god-ray samples", "OpenXrFoveatedGodRays",
                    "Use fewer god-ray samples in the outer foveation ring. Applies immediately while foveation is active.");
                Section("Movement and leaning");
                Choice("Movement direction", "VrPlayerFacing", ["controller", "player"], ["Controller Facing", "Player Facing"],
                    () => draft["VrPlayerFacing"]?.GetValue<bool>() == true ? "player" : "controller",
                    value => draft["VrPlayerFacing"] = value == "player");
                DistanceRow("Lean Distance", "VrLeanDistanceCm",
                    "How far you can lean before your feet follow. At zero they follow immediately.");
                Section("Physical crouching");
                Text("Distances below standing height. Release must be closer to standing than entry.");
                CrouchDistances();
                Section("World map");
                Switch("3D map and elevation cache", "VrMapRelief",
                    "Show terrain relief and remember elevations in visited areas. Turning this off stops capture and leaves existing cache data on disk.");
                Slider("Terrain relief", "VrMapHeightCm", " cm",
                    "Vertical scale of the terrain, from 10 to 40 cm. Use the 3D map and elevation cache switch to turn relief off.");
                Switch("High resolution map mesh (experimental)", "VrHighResolutionMapMesh",
                    "Use a 192 x 192 terrain mesh instead of 96 x 96. This does not change the height texture resolution.");
                SecondColumn();
                Section("Panels and controls");
                Switch("Use right hand as Primary Hand", "VrRightPrimaryHand",
                    "Off: left hand. On: right hand. Changes pointing and aiming without swapping button or stick assignments.");
                Switch("Show VR crosshair", "VrShowCrosshair",
                    "Show the crosshair at your gameplay aim point in VR. Does not change Aim Prompts or the block outline.");
                Slider("HUD distance", "VrHudDistanceCm", " cm",
                    "Move the hotbar, passive chat, and minimap forward or back together.");
                Slider("Panel thickness", "VrPanelThicknessCm", " cm",
                    "Depth of the panel edges behind the artwork. Zero makes the panels thin again.");
                Switch("VR control depth (experimental)", "VrControlDepth",
                    "Enable raised and recessed areas, animated controls and 3D inventory previews.");
                Slider("Panel protrusion", "VrPanelRaiseCm", " cm", "How far raised areas such as title bars project from the panel.");
                Slider("Panel recession", "VrPanelRecessCm", " cm", "How far inset areas sit behind the panel.");
                Slider("Control hover lift", "VrControlLiftCm", " cm", "How far a control lifts from its panel when pointed at.");
                Slider("Raised artwork opacity", "VrRaisedArtworkOpacityPercent", "%",
                    "How much to remove transparency from raised buttons and panels. Clear pixels stay clear. Sliders, dropdowns and toggles keep their original opacity.");
                Section("Items and previews");
                Slider("Inventory item lift", "VrItemLiftCm", " cm", "How far the 3D item sits above its slot.");
                Slider("Character preview lift", "VrPreviewLiftCm", " cm", "How far character models move toward the panel face.");
                break;
            case "Performance":
                Switch("Chunk visibility walk", "ChunkVisibilityWalk");
                Switch("Flood-fill chunk visibility", "BfsChunkVisibility");
                Switch("Indexed flood-fill visibility", "IndexedChunkVisibility");
                Switch("GPU terrain occlusion culling", "TerrainOcclusionCull");
                Switch("Entity occlusion culling", "EntityOcclusionCull");
                Switch("Skip foliage in far shadows", "ShadowFarFoliage");
                Switch("Cull distant entity shadows", "EntityShadowCull");
                Slider("Entity shadow distance (blocks)", "EntityShadowDistance");
                Switch("Skip unchanged chunk upload sorting", "UploadQueueSortSkip");
                Switch("Reuse chunk mesh buffers", "MeshPartPool");
                Switch("Parallel chunk reads (next world)", "ParallelChunkReads");
                DefinedChoice("Worldgen workers", "WorldgenWorkers");
                Switch("Parallel Terrain columns", "ParallelTerrainGeneration");
                Switch("Reuse occlusion hierarchy storage", "OcclusionStorageReuse");
                Switch("World map page cache", "WorldMapPageCache");
                Switch("Reuse pathfinding nodes", "PathfindingNodePool");
                Switch("SIMD frustum tests", "SimdFrustumTests");
                Switch("Reuse physics client lists", "PhysicsCollectionReuse");
                Switch("Batch physics activation capacity", "PhysicsActivationBatch");
                Switch("Reuse audio decode buffers", "AudioDecodeBufferReuse");
                Switch("Cache translation lookups", "TranslationLookupCache");
                Switch("Reuse cloud tile coordinates", "CloudCoordinateReuse");
                Switch("Cache weather wind samples", "WeatherWindSampleCache");
                SecondColumn();
                Switch("Skip distant particle spawns", "ParticleDistanceGate");
                Switch("Limit particle quantities", "ParticleBudgets");
                Slider("Particle density (%)", "ParticleQuantityPercent");
                Slider("Particles per spawn (0: unlimited)", "ParticleSpawnLimit");
                Slider("Live particles per pool (0: unlimited)", "ParticlePoolLimit");
                Switch("Merge settled drops sooner (singleplayer)", "EarlyItemMerge");
                Text("Particle limits apply live to cubes and quads, including mod effects. Effects marked to ignore user settings are preserved. Lowering the live limit stops new spawns until the pool falls below it; existing particles finish normally. Drop merging preserves matching attributes, player ownership and the game's automatic stack rules.");
                Switch("Cull distant dropped items", "DroppedItemCull");
                Slider("Dropped item distance (blocks)", "DroppedItemDistance");
                Switch("Allocation-free animation checks", "AnimationLinqFree");
                Switch("Falling block mesh fix", "FallingBlockMeshFix");
                Switch("Villager outfit cache", "OutfitShapeCache");
                Switch("Reuse inventory render info", "GuiItemRenderInfoReuse");
                Switch("Animated block distance LOD", "AnimatedBlockLod");
                Switch("Cache dynamic light scans", "DynamicLightScanCache");
                Switch("Allocation-free nearest lights", "NearestLightSelection");
                Switch("Spread entity mesh rebuilds", "EntityRetessellationBudget");
                Switch("Batch entity lighting", "EntityLightBatch");
                Switch("Cache outfit animator builds", "OutfitAnimatorCache");
                Switch("Distant chisel mesh LOD", "ChiselMeshLod");
                Slider("Chisel LOD distance (blocks)", "ChiselLodDistance");
                Switch("Cache fruiting-bush shape parsing", "ShapeParseCache");
                Switch("Prepare outfit metadata off-thread", "OutfitMetadataPreparation");
                string unavailable = RuntimeControl.Presentation.Read() is { } performance
                    ? string.Join("\n", performance().Split('\n').Where(line => line.Contains(": unavailable (", StringComparison.Ordinal)).Select(line => line.Trim()))
                    : "";
                if (unavailable.Length != 0) Text("Unavailable in this game version:\n" + unavailable);
                Text("These ports trade small visual differences or none at all for smoother frames. Parallel chunk reads apply at the next world load; the other controls apply live. Worldgen and chunk reads affect singleplayer only. The map cache retains the normal renderer when a view exceeds its resident-page budget.");
                break;
            default:
                string status = RuntimeControl.Presentation.Read() is { } read
                    ? read() : "Renderer runtime is unavailable.";
                foreach (string line in status.Split('\n'))
                    Text(line, gap: 4);
                Text("Input preparation is not proof that generated frames were presented. Reported counts are shown when available.");
                break;
        }
        y = Math.Max(y, leftBottom);
        columnX = 0;
        columnWidth = width;
        if (errorMessage != null) { ErrorContentY = y; Text(errorMessage); }
        if (controllerPending)
        {
            Text("Applying settings and opening controller settings...");
            Text("Settings have been saved. Cancel stops opening the controller panel; saved settings remain applied.");
        }
        else if (showSaveHint) Text(SaveHint);
        if (includeFooter) AddFooter(composer, width, y + 8, canInteract);
        height = y + (includeFooter ? 54 : 0);
        return () => { foreach (var action in initialize) action(); initializing = false; };

        void SecondColumn()
        {
            if (!split) return;
            leftBottom = y;
            columnX = columnWidth + columnGap;
            y = top;
        }
        void ImageRow(Action compose)
        {
            double start = y;
            compose();
            y = Math.Max(y, start + (stacked ? 72 : Math.Max(rowHeight, labelWidth < 170 ? 60 : 42)));
        }
        void LiveImageSummary(bool vr)
        {
            string Read()
            {
                if (RuntimeControl.ImageStatus.Read() is not { } read) return "Renderer runtime is unavailable.";
                var status = JsonSerializer.Deserialize<ImageStatus>(read());
                return status?.Summary(vr) ?? (availabilityReady ? "Waiting for world output." : "Renderer inactive.");
            }
            string current = Read();
            string key = vr ? "vulkanstory-vr-status" : "vulkanstory-image-status";
            var bounds = ElementBounds.Fixed(columnX, y, columnWidth, columnWidth < 340 ? 172 : 124);
            var label = new GuiElementDynamicText(composer.Api, current, CairoFont.WhiteSmallText(), bounds);
            composer.AddInteractiveElement(label, key);
            y += bounds.fixedHeight + 8;
            refreshVisibleText = () =>
            {
                string next = Read();
                if (current == next) return;
                label.SetNewText(next, false, true, false);
                current = next;
            };
        }
        void Text(string label, string? elementKey = null, double gap = 8)
        {
            if (string.IsNullOrWhiteSpace(label)) return;
            Label(label, CairoFont.WhiteSmallText(), ElementBounds.Fixed(columnX, y, columnWidth, 1),
                elementKey ?? "vulkanstory-text-" + textSequence++);
            y += lastLabelHeight + gap;
        }
        void Section(string title)
        {
            if (y != top) y += 12;
            Label(title, CairoFont.WhiteMediumText(),
                ElementBounds.Fixed(columnX, y, columnWidth, 26));
            y += lastLabelHeight + 10;
        }
        GuiComposer Label(string text, CairoFont font, ElementBounds bounds, string? elementKey = null)
        {
            lastLabelHeight = bounds.fixedHeight;
            controlY = y;
            if (!embedded && elementKey == null) return composer.AddStaticText(text, font, bounds);
            if (string.IsNullOrEmpty(text)) return composer;
            var label = new GuiElementDynamicText(composer.Api, text, font, bounds);
            composer.AddInteractiveElement(label, elementKey ?? "vulkanstory-text-" + textSequence++);
            bounds.CalcWorldBounds();
            label.AutoHeight();
            lastLabelHeight = bounds.fixedHeight;
            controlY = y + (stacked ? lastLabelHeight + 6 : split ? 4 : 0);
            return composer;
        }
        void DebugView()
        {
            string[] labels = ["Off", "Motion vectors", "Reactive mask", "Writer validity", "Motion overlay"];
            int value = Math.Clamp(draft["TaaDebugView"]?.Deserialize<int>() ?? 0, 0, labels.Length - 1);
            Label("Temporal debug view", CairoFont.WhiteSmallishText(), ElementBounds.Fixed(columnX, y, labelWidth, labelHeight))
                .AddButton(labels[value], () => { if (Editable()) { draft["TaaDebugView"] = (value + 1) % labels.Length; Preview(); refresh = true; } return true; },
                    StockButtonBounds(labels[value], columnX + controlOffset, controlY));
            y = Math.Max(y + rowHeight, controlY + 52);
        }
        void NextRow() => y += stacked ? lastLabelHeight + 46 : Math.Max(rowHeight, lastLabelHeight + 12);
        void Switch(string label, string key, string? tooltip = null)
        {
            bool value = draft[key]?.GetValue<bool>() ?? false;
            Label(label, CairoFont.WhiteSmallishText(), ElementBounds.Fixed(columnX, y, labelWidth, labelHeight))
                .AddSwitch(next => { if (Editable()) { draft[key] = next; Preview(); } }, ElementBounds.Fixed(columnX + controlOffset, controlY, 35, 26), key);
            Hint(key, tooltip, includeSwitch: true);
            initialize.Add(() => composer.GetSwitch(key).SetValue(value)); NextRow();
        }
        void Hint(string key, string? tooltip, bool includeSwitch = false)
        {
            if (tooltip == null) return;
            double w = includeSwitch ? Math.Max(labelWidth, controlOffset + 35) : labelWidth;
            double h = includeSwitch ? Math.Max(lastLabelHeight, controlY - y + 26) : lastLabelHeight;
            var hover = new GuiElementHoverText(composer.Api, tooltip, CairoFont.WhiteSmallText(), 250,
                ElementBounds.Fixed(columnX, y, w, h));
            composer.AddInteractiveElement(hover, key + "-hint");
            hover.InsideClipBounds = hoverClip;
        }
        void CrouchDistances()
        {
            const string enter = "VrSneakEnterCm", release = "VrSneakReleaseCm";
            float Read(string key) => draft[key]?.Deserialize<float>() ?? RendererChoices.Range(key).Fallback;
            void Sync()
            {
                var pair = RendererChoices.SneakDistances(Read(enter), Read(release));
                draft[release] = pair.Release;
                var range = RendererChoices.Range(release);
                composer.GetSlider(release).SetValues((int)pair.Release, range.SliderMin, (int)pair.Enter - 1, range.Step);
                composer.GetDynamicText(release + "-value").SetNewText(Centimetres((int)pair.Release), false, true, false);
            }
            DistanceRow("Enter sneak", enter, "How far below standing height you must crouch to sneak.", Sync);
            DistanceRow("Release sneak", release, "Rise to within this distance of standing height to stop physical sneak.");
            initialize.Add(Sync);
        }
        static string Centimetres(int value) => $"{value}\u00a0cm";
        void DistanceRow(string label, string key, string tooltip, Action? changed = null)
        {
            var row = DistanceLayout(columnWidth, labelWidth);
            Label(label, CairoFont.WhiteSmallishText(), ElementBounds.Fixed(columnX, y, row.Label, labelHeight));
            var font = CairoFont.WhiteSmallishText();
            font.Orientation = EnumTextOrientation.Right;
            var bounds = ElementBounds.Fixed(columnX + row.Label, y, row.Value, labelHeight);
            var range = RendererChoices.Range(key);
            int initial = (int)MathF.Round(draft[key]?.Deserialize<float>() ?? range.Fallback);
            composer.AddInteractiveElement(new GuiElementDynamicText(composer.Api, Centimetres(initial), font, bounds), key + "-value");
            if (row.Stack) controlY = y + Math.Max(26, lastLabelHeight) + 6;
            SliderControl(key, tooltip, row.Stack ? 0 : controlOffset, row.Stack ? columnWidth : controlWidth, next =>
            {
                composer.GetDynamicText(key + "-value").SetNewText(Centimetres(next), false, true, false);
                changed?.Invoke();
            });
            if (row.Stack) y = controlY + 40;
            else NextRow();
        }
        void Slider(string label, string key, string? units = null, string? tooltip = null)
        {
            var range = RendererChoices.Range(key);
            int value = (int)MathF.Round((draft[key]?.Deserialize<float>() ?? range.Fallback) * range.Scale);
            string? valueKey = units != null ? key + "-value" : key == "FrameGenerationMultiplier" ? "vulkanstory-multiplier-value" : null;
            string Caption(int current)
            {
                string amount = $"{current / range.Scale:0.#}{units ?? "x"}";
                return valueKey == null ? label : $"{label} ({amount})";
            }
            Label(Caption(Math.Clamp(value, range.SliderMin, range.SliderMax)), CairoFont.WhiteSmallishText(),
                ElementBounds.Fixed(columnX, y, labelWidth, labelHeight), valueKey);
            SliderControl(key, tooltip, controlOffset, split ? Math.Min(160, controlWidth) : controlWidth, current =>
            {
                if (valueKey != null) composer.GetDynamicText(valueKey).SetNewText(Caption(current), false, true, false);
            });
            NextRow();
        }
        void SliderControl(string key, string? tooltip, double offset, double length, Action<int> refreshValue)
        {
            var range = RendererChoices.Range(key);
            composer.AddSlider(next =>
                {
                    if (!Editable()) return true;
                    draft[key] = next / range.Scale;
                    refreshValue(next);
                    Preview();
                    return true;
                }, ElementBounds.Fixed(columnX + offset, controlY, length, 26), key);
            Hint(key, tooltip);
            initialize.Add(() =>
            {
                int value = (int)MathF.Round((draft[key]?.Deserialize<float>() ?? range.Fallback) * range.Scale);
                composer.GetSlider(key).SetValues(Math.Clamp(value, range.SliderMin, range.SliderMax),
                    range.SliderMin, range.SliderMax, range.Step);
            });
        }
        void Choice(string label, string key, string[] values, string[] labels,
            Func<string>? read = null, Action<string>? write = null)
        {
            string Current() => read != null ? read() : key switch
            {
                "FrameGenerationMultiplier" => (draft[key]?.GetValue<int>() ?? 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => draft[key]?.GetValue<string>() ?? values[0]
            };
            string? Refusal(string value)
            {
                string provider = draft["Upscaler"]?.GetValue<string>() ?? "off";
                string generation = draft["FrameGeneration"]?.GetValue<string>() ?? "off";
                if (key is "Upscaler" or "FrameGeneration")
                    return value == "off" ? null : !availabilityReady ? "Renderer inactive" : unavailable.GetValueOrDefault(key + "." + value);
                if (key is "UpscalerQuality" or "DlssPreset")
                {
                    if (provider == "off") return "Select an upscaler first";
                    if (!availabilityReady) return "Renderer inactive";
                    if (unavailable.TryGetValue("Upscaler." + provider, out string? reason)) return reason;
                    if (key == "UpscalerQuality" && !RendererChoices.Contains(key, value, xess: provider == "xess"))
                        return "Requires XeSS";
                }
                if (key == "FrameGenerationMultiplier")
                {
                    if (generation == "off") return "Select frame generation first";
                    if (!availabilityReady) return "Renderer inactive";
                    if (unavailable.TryGetValue("FrameGeneration." + generation, out string? reason)) return reason;
                    if (unavailable.TryGetValue("FrameGenerationMaximum." + generation, out string? maximum) &&
                        int.TryParse(maximum, out int limit) && int.Parse(value) > limit)
                        return "Exceeds the provider limit";
                }
                return null;
            }
            int index = Array.FindIndex(values, value => value == Current());
            if (index < 0) index = 0;
            Label(label, CairoFont.WhiteSmallishText(), ElementBounds.Fixed(columnX, y, labelWidth, labelHeight));
            bool[] enabled = values.Select(value => Refusal(value) == null).ToArray();
            var dropdown = new RendererChoiceDropDown(composer.Api, values, labels, enabled, index, value =>
                {
                    if (!Editable() || Refusal(value) != null) return;
                    if (write != null) write(value);
                    else if (key == "FrameGenerationMultiplier") draft[key] = int.Parse(value);
                    else draft[key] = value;
                    // XeSS-only quality modes fall back when another provider is selected.
                    if (key == "Upscaler" && draft[key]?.GetValue<string>() != "xess" &&
                        draft["UpscalerQuality"]?.GetValue<string>() is string quality &&
                        RendererChoices.Contains("UpscalerQuality", quality, xess: true) &&
                        !RendererChoices.Contains("UpscalerQuality", quality))
                        draft["UpscalerQuality"] = "quality";
                    Preview();
                    if (key is "Upscaler" or "FrameGeneration") refresh = true;
                },
                    ElementBounds.Fixed(columnX + controlOffset, controlY, controlWidth, 28), Editable);
            composer.AddInteractiveElement(dropdown, key);
            viewport?.Choices.Add(dropdown);
            NextRow();
            if (CurrentPageName != "Image" && Refusal(Current()) is string reason) Text(label + ": " + reason);
        }
    }
    private const double InlineRowWidth = 480, RowGap = 15;

    private static double TextWidth(string label, CairoFont font)
    {
        var bounds = ElementBounds.Fixed(0, 0, 0, 0);
        font.AutoBoxSize(label, bounds);
        return Math.Ceiling(bounds.fixedWidth);
    }

    private static (bool Stack, double Label, double Control) MeasuredRow(double width, double label,
        double control, double reserved = 0)
    {
        if (label + reserved + RowGap + control > width) return (true, width, width);
        double column = Math.Clamp(width * .45, control, Math.Max(control, width - label - reserved - RowGap));
        return (false, width - column - reserved - RowGap, column);
    }

    private static (bool Stack, double Label, double Control) ResponsiveRow(double width, double labelWidth,
        double reserved = 0)
    {
        bool stack = width < InlineRowWidth || labelWidth < 160 + reserved;
        return (stack, (stack ? width : labelWidth) - reserved, stack ? width : width - labelWidth - RowGap);
    }

    internal static (bool Stack, double Label, double Value) DistanceLayout(double width, double labelWidth)
    {
        const double value = 68;
        var row = ResponsiveRow(width, labelWidth, value);
        return (row.Stack, row.Label, value);
    }

    /// <summary>Adds guarded Cancel and Save buttons; Save is disabled while a controller transition is pending.</summary>
    internal GuiComposer AddFooter(GuiComposer composer, double width, double y, Func<bool>? canInteract = null,
        bool showSaveHint = false)
    {
        bool Live() => canInteract?.Invoke() != false;
        string cancel = Vintagestory.API.Config.Lang.Get("Cancel");
        string saveLabel = Vintagestory.API.Config.Lang.Get("Save");
        var saveBounds = StockButtonBounds(saveLabel, 0, y);
        var cancelBounds = StockButtonBounds(cancel, 0, y);
        saveBounds.fixedX = width - saveBounds.fixedWidth;
        cancelBounds.fixedX = saveBounds.fixedX - 15 - cancelBounds.fixedWidth;
        if (showSaveHint)
        {
            double rowHeight = cancelBounds.fixedHeight + 2 * cancelBounds.fixedPaddingY;
            var font = CairoFont.WhiteSmallText();
            font.Orientation = EnumTextOrientation.Right;
            var bounds = ElementBounds.Fixed(0, y, cancelBounds.fixedX - 15, rowHeight);
            var hint = new GuiElementDynamicText(composer.Api, SaveHint, font, bounds);
            composer.AddInteractiveElement(hint, "vulkanstory-save-hint");
            bounds.CalcWorldBounds();
            hint.AutoHeight();
            bounds.fixedY += Math.Max(0, (rowHeight - bounds.fixedHeight) / 2);
        }
        composer.AddButton(cancel, () => Live() ? Cancel() : true, cancelBounds, key: "vulkanstory-cancel")
            .AddButton(saveLabel, () => Live() && !controllerPending ? Save() : true, saveBounds, key: "vulkanstory-save");
        if (controllerPending || layout?.Edit != null) composer.GetButton("vulkanstory-save").Enabled = false;
        return composer;
    }
}

/// <summary>Stock dropdown visuals with disabled entries and guarded mouse/keyboard selection.</summary>
internal sealed class RendererChoiceDropDown : GuiElementDropDown
{
    private readonly bool[] available;
    private readonly Func<bool> editable;
    private int acceptedIndex;

    internal RendererChoiceDropDown(ICoreClientAPI api, string[] values, string[] labels, bool[] available,
        int selectedIndex, Action<string> changed, ElementBounds bounds, Func<bool> editable)
        : base(api, values, labels.Select((label, index) => available[index] ? label :
            "<font color=\"#777777\">" + label + "</font>").ToArray(), selectedIndex, null, bounds,
            CairoFont.WhiteSmallishText(), false)
    {
        this.available = available;
        this.editable = editable;
        acceptedIndex = selectedIndex;
        onSelectionChanged = (value, selected) =>
        {
            int index = Array.IndexOf(values, value);
            if (!selected || !editable() || index < 0 || !available[index])
            { SetSelectedIndex(acceptedIndex); return; }
            if (index == acceptedIndex) return;
            acceptedIndex = index;
            changed(value);
        };
    }

    private void MoveSelection(int start, int direction, bool hover)
    {
        for (int step = 0; step < available.Length; step++)
        {
            int index = (start + direction * step + available.Length * 2) % available.Length;
            if (!available[index]) continue;
            listMenu.HoveredIndex = index;
            if (!hover)
            {
                SetSelectedIndex(index);
                onSelectionChanged?.Invoke(listMenu.Values[index], true);
            }
            return;
        }
    }

    public override void OnKeyDown(ICoreClientAPI api, KeyEvent args)
    {
        if (!HasFocus || !editable()) return;
        bool open = listMenu.IsOpened;
        int current = open ? listMenu.HoveredIndex : acceptedIndex;
        if (args.KeyCode is (int)GlKeys.Up or (int)GlKeys.Down or (int)GlKeys.Home or (int)GlKeys.End)
        {
            int direction = args.KeyCode is (int)GlKeys.Up or (int)GlKeys.End ? -1 : 1;
            int start = args.KeyCode == (int)GlKeys.Home ? 0 : args.KeyCode == (int)GlKeys.End
                ? available.Length - 1 : current + direction;
            MoveSelection(start, direction, open);
            args.Handled = true;
            return;
        }
        if (open && (args.KeyCode is (int)GlKeys.Enter or (int)GlKeys.KeypadEnter) &&
            (current < 0 || current >= available.Length || !available[current]))
        { args.Handled = true; return; }
        base.OnKeyDown(api, args);
    }

    public override void OnMouseWheel(ICoreClientAPI api, MouseWheelEventArgs args)
    {
        if (!editable()) return;
        if (HasFocus && !listMenu.IsOpened && IsPositionInside(api.Input.MouseX, api.Input.MouseY))
        {
            int direction = args.delta > 0 ? -1 : 1;
            MoveSelection(acceptedIndex + direction, direction, false);
            args.SetHandled(true);
            return;
        }
        base.OnMouseWheel(api, args);
    }
}
