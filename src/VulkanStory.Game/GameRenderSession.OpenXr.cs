using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.API.MathTools;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    internal int OpenXrEye { get; private set; } = -1;
    internal bool OpenXrScreenReplay { get; private set; }
    internal (int Width, int Height) RenderExtent =>
        OpenXrScreenReplay ? Device.OpenXrMenuExtent :
            device?.OpenXr?.EyeExtent(OpenXrEye == 1 ? 1 : 0) ?? Window.PixelSize;
    internal (int Width, int Height) UiInputExtent => openXrMirrorExtent ?? RenderExtent;
    private ClientMain? eyeClient;
    internal ClientMain? WorldGuiClient => eyeClient;
    private bool eyeCameraApplied;
    private bool eyeSceneBlitted;
    private bool eyeSceneComposed;
    private bool letterboxOpenXrDesktopMirror;
    private int openXrMirrorTexture;
    private (int Width, int Height)? openXrMirrorExtent;
    private (int Width, int Height) openXrMenuLayoutExtent;
    private bool frontEndPanelRetained;
    private bool frontEndSubmittedThisFrame;
    private VrMenuPanels? menuPanels;
    internal VrMenuPanels MenuPanels => menuPanels ??= new(Device, Graphics, Input.Input, platform.Logger, VrMenuPanelCatalog.Stock);
    internal void CloseVrDialog(GuiDialog dialog) => menuPanels?.CloseDialog(dialog);
    private bool worldPairCopiedThisFrame;
    private readonly double[] centreCamera = new double[16], centreOrigin = new double[16], centreProjection = new double[16];
    private double centreEyeX, centreEyeY, centreEyeZ;
    private bool referenceReady;
    private Quaternion referenceRotation;
    internal Quaternion GameplayHudBodyBasis => Quaternion.Inverse(
        Quaternion.Concatenate(Device.OpenXr!.LocalToAnchorRotation, referenceRotation));
    private Quaternion eyeToGameRotation;
    private Performance.TerrainOcclusionCull.StereoBounds? openXrTerrainBounds;
    private static readonly AccessTools.FieldRef<ScreenManager, GuiScreen> ActiveScreen = AccessTools.FieldRefAccess<ScreenManager, GuiScreen>("CurrentScreen");
    private static readonly AccessTools.FieldRef<GuiScreenRunningGame, ClientMain?> RunningClient =
        AccessTools.FieldRefAccess<GuiScreenRunningGame, ClientMain?>("runningGame");
    private static readonly AccessTools.FieldRef<ClientMain, FrustumCulling> EyeFrustum =
        AccessTools.FieldRefAccess<ClientMain, FrustumCulling>("frustumCuller");

    internal bool TryRenderOpenXr(ScreenManager manager, float delta, Action<ScreenManager, float> render,
        bool worldGuiReady, bool renderEyes)
    {
        GuiScreen screen = ActiveScreen(manager);
        var xr = Device.OpenXr!;
        MenuPanels.DepthSettings = services.RendererSettings.Settings;
        ConfigureMinimapScenarioDepth();
        if (MapReliefHarness && MenuPanels.DepthSettings.VrHighResolutionMapMesh != HighResolutionMapMeshHarness)
            MenuPanels.DepthSettings = MenuPanels.DepthSettings with { VrHighResolutionMapMesh = HighResolutionMapMeshHarness };
        if (screen is GuiScreenRunningGame running)
        {
            ClientMain? client = RunningClient(running);
            using var controlRecording = new VrControlArtwork.RecordingScope(renderEyes && worldGuiReady &&
                (DialogWorkspaceHarness.Enabled ? WorkspaceBakedArtworkEnabled : services.RendererSettings.Settings.VrControlDepth));
            MenuPanels.StartWorldFrame(client is { disposed: false } && renderEyes && worldGuiReady &&
                composition?.Holding != true ? (client.api.Gui as GuiAPI)?.guimgr : null, delta,
                DialogWorkspaceHarness.Enabled ? WorkspaceBakedArtworkEnabled || WorkspaceInventoryShelfScenario ||
                    MapReliefHarness || CreativeShelfHarness || CharacterPreviewHarness || CharacterEquipmentHarness
                    : services.RendererSettings.Settings.VrControlDepth);
            if (!renderEyes) return false;
            if (!ReferenceEquals(screen, ActiveScreen(manager)) ||
                client is not { disposed: false, exitToMainMenu: false, exitToDisconnectScreen: false })
            {
                // Let the stock screen finish the transition once, without stereo replay.
                MenuPanels.ResetWorldDialog();
                MenuPanels.ReleaseGameplayHud();
                xr.SuppressFrame();
                return false;
            }
            if (!worldGuiReady)
            {
                MenuPanels.ResetWorldDialog();
                MenuPanels.ReleaseGameplayHud();
                // Allow the stock desktop frame to advance without drawing a
                // premature world image into the retained loading panel.
                render(manager, delta);
                PresentRetainedFrontEnd();
                return true;
            }
            var hudFixture = ConfigureHudFixture();
            ConfigurePassiveChatDepth();
            worldPairCopiedThisFrame = RenderOpenXrWorld(manager, screen, delta, render, hudFixture);
            if (!worldPairCopiedThisFrame && frontEndPanelRetained && xr.ShouldRender)
            {
                xr.DiscardProjection();
                PresentRetainedFrontEnd();
            }
            return true;
        }

        MenuPanels.ResetWorldDialog();
        MenuPanels.ReleaseGameplayHud();
        RenderOpenXrFrontEnd(manager, screen, delta, render);
        return true;
    }

    private void PresentRetainedFrontEnd()
    {
        if (!frontEndPanelRetained || Device.OpenXr is not { ShouldRender: true }) return;
        Device.SelectOpenXrMenuFramebuffer(Device.OpenXrMenuExtent);
        int panelTexture;
        try { panelTexture = Device.DefaultColorTextureId; }
        finally { Device.SelectOpenXrMenuFramebuffer(null); }
        // The interactive screen is no longer current. Keep its last panel
        // image, but retire its pointer and button state immediately.
        frontEndSubmittedThisFrame = MenuPanels.DrawFrontEnd(panelTexture, retained: true,
            observeEye: PassiveChatHarness ? CapturePassiveChatLoadingEye :
                MinimapHarness ? CaptureMinimapLoadingEye :
                GameplayCrosshairHarness ? CaptureCrosshairFrontEndEye :
                GameplayHudPriorityHarness ? CaptureHudPriorityLoadingEye : null);
    }

    private void RenderOpenXrFrontEnd(ScreenManager manager, GuiScreen screen, float delta,
        Action<ScreenManager, float> render)
    {
        var (oldWidth, oldHeight) = (platform.WindowSize.Width, platform.WindowSize.Height);
        var extent = Window.PixelSize;
        if (extent.Width <= 0 || extent.Height <= 0)
            extent = openXrMenuLayoutExtent != default ? openXrMenuLayoutExtent : Window.DisplaySize;
        Device.SelectOpenXrMenuFramebuffer(extent);
        OpenXrScreenReplay = true;
        using var controlRecording = new VrControlArtwork.RecordingScope(FrontEndControlDepth());
        try
        {
            var (width, height) = RenderExtent;
            platform.WindowSize.Width = width;
            platform.WindowSize.Height = height;
            Graphics.LoadFramebuffer(EnumFrameBuffer.Default);
            ClearOpenXrScreen();
            if (openXrMenuLayoutExtent != (width, height))
            {
                ScreenManager.GuiComposers?.MarkAllDialogsForRecompose();
                screen.OnWindowResized(width, height);
                openXrMenuLayoutExtent = (width, height);
            }
            MenuPanels.PrepareFrontEnd(screen, (width, height), FrontEndControlDepth());
            MenuPanels.RenderFrontEndControls(() => render(manager, delta), FrontEndControlDepth(), delta);
            CaptureOpenXrUiImage();
            frontEndPanelRetained = true;
        }
        finally
        {
            OpenXrScreenReplay = false;
            Device.SelectOpenXrMenuFramebuffer(null);
            platform.WindowSize.Width = oldWidth;
            platform.WindowSize.Height = oldHeight;
            Graphics.LoadFramebuffer(EnumFrameBuffer.Default);
        }
        GuiScreen current = ActiveScreen(manager);
        bool changed = !ReferenceEquals(screen, current);
        if (changed)
        {
            bool enteringGameplay = current is GuiScreenRunningGame;
            MenuPanels.EndPointer(enteringGameplay);
        }
        try
        {
            frontEndSubmittedThisFrame = MenuPanels.DrawFrontEnd(openXrMirrorTexture,
                interactive: !changed && GameInputBridge.AllowsMenuPointer(screen),
                observeEye: GameplayCrosshairHarness && (screen is GuiScreenLoadingGame || crosshairStep == CrosshairStep.FrontEnd)
                    ? CaptureCrosshairFrontEndEye
                    : screen is GuiScreenLoadingGame
                        ? PassiveChatHarness ? CapturePassiveChatLoadingEye :
                            MinimapHarness ? CaptureMinimapLoadingEye :
                            GameplayHudPriorityHarness ? CaptureHudPriorityLoadingEye : null
                        : null);
        }
        finally { MenuPanels.FlattenFrontEndControls(); }

        bool FrontEndControlDepth() => VrControlDepthScenario.Enabled
            ? MenuPanels.ControlDepthScenarioOptIn : services.RendererSettings.Settings.VrControlDepth;
    }

    private bool RenderOpenXrWorld(ScreenManager manager, GuiScreen screen, float delta,
        Action<ScreenManager, float> render, HudFixture hudFixture)
    {
        eyeClient = null;
        gameplayCrosshair = null;
        gameplayAimInfo = gameplayAimHelp = default;
        gameplayAimInfoMirror = 0;
        MenuPanels.BeginWorldCaptureFrame();
        MenuPanels.BeginGameplayHudFrame();
        if (MapReliefHarness && workspaceStage == WorkspaceScenario.MapPan) pendingMapDepthFrame = null;
        bool drawDesktopMirror = !Device.SuppressOpenXrDesktopMirror && !Window.RelativeMouseMode;
        captureGameplayAimMirror = drawDesktopMirror;
        int dialogMirror = 0;
        VrMenuPanels.Visuals dialogVisuals = default;
        VrMenuPanels.PreparedHud hud = default;
        VrMenuPanels.PreparedHud chat = default;
        VrMenuPanels.PreparedHud minimap = default;
        string? dialogPanel = null;
        if (SharedOpenXrShadowsEnabled)
        {
            farOpenXrShadow = default;
            nearOpenXrShadow = default;
        }
        var sharedBounds = openXrTerrainBounds ??= new();
        var previousBounds = Performance.TerrainOcclusionCull.SetStereoBounds(sharedBounds);
        try
        {
            for (int eye = 0; eye < 2; eye++)
            {
                OpenXrEye = eye;
                Device.TerrainEyeIndex = eye;
                eyeCameraApplied = eyeSceneBlitted = eyeSceneComposed = false;
                Graphics.Stated.UiImageFramebuffer = 0;
                Device.RedirectDefaultFramebuffer(0);
                SelectEyeRasterTargets(eye);
                if (eye == 0 && !Window.RelativeMouseMode) ClearOpenXrScreen();
                Device.SetXrFoveationEye(eye);
                Graphics.SceneNoHudCaptured = Graphics.UpscaledThisFrame = Graphics.UpscaledCompositeReady = false;
                Graphics.TaaResolvedThisFrame = Graphics.GodRaysInScene = false;
                if (timedOpenXrValidation && XrRuntime.ProfileTimedRun)
                {
                    long tested = Performance.PerformanceCounters.OcclusionTests;
                    long culled = Performance.PerformanceCounters.OcclusionCulled;
                    render(manager, eye == 0 ? delta : 0);
                    profileTerrainFrame[eye] = (
                        Performance.PerformanceCounters.OcclusionTests - tested,
                        Performance.PerformanceCounters.OcclusionCulled - culled);
                }
                else render(manager, eye == 0 ? delta : 0);
                Device.SetXrFoveationEye(-1);
                Graphics.ComposeUiTarget();
                if (!ReferenceEquals(screen, ActiveScreen(manager)))
                {
                    if (!frontEndPanelRetained) Device.OpenXr!.SuppressFrame();
                    return false;
                }
                if (!eyeSceneBlitted)
                {
                    if (frontEndPanelRetained) return false;
                    if (eye == 0 && drawDesktopMirror)
                    {
                        CaptureOpenXrUiImage();
                        Device.OpenXr!.SuppressFrame();
                        return false;
                    }
                    Device.OpenXr!.SuppressFrame(!platform.DoPostProcessingEffects ||
                        !GameFramebufferBindings.OffscreenEnabled(platform)
                        ? "Unsupported OpenXR world configuration: enable offscreen rendering and post-processing. No scene layer submitted."
                        : eyeCameraApplied
                            ? "OpenXR world has no completed pre-UI output. No scene layer submitted."
                            : null);
                    return false;
                }
                if (composition?.Holding != true)
                {
                    var (hotbarMirror, meterMirror) = MenuPanels.GameplayHudMirror;
                    if (eye == 0 && drawDesktopMirror && !MenuPanels.HasWorldPanel &&
                        (hotbarMirror != 0 || meterMirror != 0 || MenuPanels.GameplayMinimapMirror != 0 ||
                            MenuPanels.PassiveChatMirror != 0 || gameplayAimInfoMirror != 0 || AimMirrorProbe))
                        dialogMirror = DrawWorldDialogMirror([]);
                    if (eye == 0 && MenuPanels.HasWorldPanel)
                    {
                        dialogPanel = VrMenuPanels.WorldPanelName;
                        bool probeAnchoredMap = MapReliefHarness && workspaceStage == WorkspaceScenario.MapPan;
                        if (!MenuPanels.TryPrepareWorldVisuals(eyeClient, mapHeightCapture, out dialogVisuals, out var dialogTextures,
                                probeAnchoredMap)) return false;
                        if (DialogWorkspaceHarness.Enabled && (WorkspaceControlDepthScenario || WorkspaceStockMotionScenario))
                            MenuPanels.RecordWorldControlDepth(dialogVisuals, workspaceStage is
                                WorkspaceScenario.DepthFixtureHover or WorkspaceScenario.DepthFixturePress,
                                WorkspaceStockMotionScenario);
                        RecordInventoryShelf(dialogVisuals);
                        RecordCharacterEquipment(dialogVisuals);
                        if (CreativeShelfHarness && workspaceStage == WorkspaceScenario.Inventory && inventoryShelfEvidence == null &&
                            workspaceInventory is { } inventory)
                            foreach (var section in inventory.Composers.Values)
                                if (section.GetElement("slotgrid") is GuiElementItemSlotGridBase { InsideClipBounds: not null } grid &&
                                    MenuPanels.MeasureInventoryShelf(dialogVisuals, inventory, grid) is { } evidence)
                                {
                                    inventoryShelfEvidence = evidence;
                                    stereoItemPixels = MenuPanels.MeasureStereoItemPixels(inventory, grid);
                                    break;
                                }
                        if (MapReliefHarness && workspaceStage == WorkspaceScenario.Map && mapReliefPixels == null)
                        {
                            Require(MenuPanels.HasMapAnnotationsForHarness(dialogVisuals.Panels),
                                "The stock player marker and coordinate tooltip were not separated from the terrain.");
                            mapReliefPixels = MeasureMapRelief(dialogVisuals);
                        }
                        if (probeAnchoredMap && dialogVisuals.MapReferenceMesh != 0)
                            MeasureMapPanDepth(dialogVisuals);
                        if (drawDesktopMirror) dialogMirror = DrawWorldDialogMirror(dialogTextures);
                    }
                    // In tracking space the body basis is fixed: the world views already
                    // apply game mouse yaw on top of each tracked eye pose. Applying game
                    // yaw again here would keep the hotbar fixed to the world on a turn.
                    if (eye == 0)
                    {
                        hud = MenuPanels.PrepareGameplayHud(GameplayHudBodyBasis,
                            MinimapHarness && !MinimapGazeIndependenceProbe ? MinimapHotbarFixture : hudFixture.Layout,
                            hudFixture.ForceVisible);
                        chat = MenuPanels.PreparePassiveChat(GameplayHudBodyBasis);
                        minimap = MenuPanels.PrepareGameplayMinimap(GameplayHudBodyBasis, eyeClient, mapHeightCapture,
                            MinimapScenarioElevation);
                    }
                    if (MinimapArtworkProbe)
                        Device.ClearNativeColor(PassDeclaration.DefaultFramebuffer, 0, 0, 0, 0, 1);
                    if (!MenuPanels.TryDrawGameplayMinimapEye(eye, minimap)) return false;
                    var hudProbe = hudFixture.Enabled ? CaptureHudProbe(eye) : default;
                    if (hudFixture.Enabled) CaptureHudPriorityWorld(eye, ref hudProbe);
                    if (!MenuPanels.TryDrawGameplayHudEye(eye, hud)) return false;
                    if (hudProbe.World != null) hudProbe.Hud = ReadGameplayHotbarEye(eye);
                    if (hudFixture.Enabled) RecordHudArtworkProbe(eye, hudProbe);
                    if (!MenuPanels.TryDrawPassiveChatEye(eye, chat)) return false;
                    if (GameplayCrosshairHarness && !AimMirrorProbe) BackCrosshairScenarioEye();
                    if (!TryDrawGameplayAimEye(eye)) return false;
                    if (dialogPanel == null) Device.CopyOpenXrEye(eye);
                    else
                    {
                        var beforeDialog = CaptureCharacterEyeBeforePanel();
                        var equipmentEye = CaptureEquipmentEyeReferences(eye, dialogVisuals);
                        if (!MenuPanels.TryComposeWorldEye(eye, dialogVisuals, dialogPanel))
                        {
                            if (dialogMirror != 0) openXrMirrorTexture = dialogMirror;
                            return false;
                        }
                        VerifyEquipmentComposedEye(eye, equipmentEye);
                        if (MapReliefHarness) DialogWorkspaceMapTrace.RecordEye(eye, dialogVisuals.Panels);
                        if (beforeDialog != null) CaptureCharacterEyeAfterPanel(eye, beforeDialog);
                    }
                    if (hudFixture.Enabled) RecordHudPriorityProbe(eye, hudProbe);
                    CapturePassiveChatEye(eye);
                    RecordMinimapEye(eye);
                    if (GameplayCrosshairHarness) CaptureCrosshairScenarioEye(eye);
                }
            }
        }
        finally
        {
            if (GameplayCrosshairHarness || MinimapDepthProbe) RestoreCrosshairSelection();
            MenuPanels.FinishWorldCaptureFrame();
            Performance.TerrainOcclusionCull.SetStereoBounds(previousBounds);
            sharedBounds?.Clear();
            OpenXrEye = -1;
            Device.TerrainEyeIndex = -1;
            Device.SetXrFoveationEye(-1);
            Graphics.Stated.UiImageFramebuffer = 0;
            Device.RedirectDefaultFramebuffer(0);
            SelectEyeRasterTargets(0);
            RestoreEyeCamera();
        }
        if (dialogMirror != 0 && composition?.Holding != true)
            openXrMirrorTexture = dialogMirror;
        // TODO(VR-01): replace the per-eye draw replay with multiview after terrain,
        // entities, post effects and mod passes all expose eye-indexed inputs.
        return composition?.Holding != true;
    }

    private void ClearOpenXrScreen()
    {
        Device.ClearNativeColor(PassDeclaration.DefaultFramebuffer, 0, 0f, 0f, 0f, 1f);
        Device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1f);
    }

    private void CaptureOpenXrUiImage()
    {
        Graphics.ComposeUiTarget();
        letterboxOpenXrDesktopMirror = !OpenXrScreenReplay;
        openXrMirrorTexture = Device.DefaultColorTextureId;
        openXrMirrorExtent = RenderExtent;
    }

    private int DrawWorldDialogMirror(IReadOnlyList<int> textures)
    {
        var (width, height) = Device.OpenXr!.EyeExtent(0);
        int source = Device.DefaultColorTextureId;
        Device.SelectOpenXrCompositionScratch(0);
        try
        {
            int mirror = Device.DefaultColorTextureId;
            TextureBlitRectangle bounds = new(0, 0, width, height);
            Device.BlitTextureRectangle(source, 0, 0, mirror, 0, 0, bounds, bounds,
                width, height, width, height, null, linear: false);
            var (hotbar, meters) = MenuPanels.GameplayHudMirror;
            if (hotbar != 0) Graphics.ComposeUiImage(hotbar, width, height);
            if (meters != 0) Graphics.ComposeUiImage(meters, width, height);
            if (MenuPanels.GameplayMinimapMirror is > 0 and var minimap) Graphics.ComposeUiImage(minimap, width, height);
            if (MenuPanels.PassiveChatMirror is > 0 and var chat) Graphics.ComposeUiImage(chat, width, height);
            if (gameplayAimInfoMirror != 0) Graphics.ComposeUiImage(gameplayAimInfoMirror, width, height);
            foreach (int texture in textures) Graphics.ComposeUiImage(texture, width, height);
            return mirror;
        }
        finally { Device.SelectOpenXrCompositionScratch(null); }
    }

    private void SelectEyeRasterTargets(int eye)
    {
        var (width, height) = Device.OpenXr!.EyeExtent(eye);
        platform.WindowSize.Width = width;
        platform.WindowSize.Height = height;
        Device.SelectOpenXrDefaultFramebuffer(eye);
        Graphics.SelectStereoTargets(eye);
    }

    internal void MarkOpenXrWorldComposed()
    {
        if (OpenXrEye >= 0 && eyeCameraApplied) eyeSceneComposed = true;
    }

    internal void MarkOpenXrWorldBlitted()
    {
        if (OpenXrEye < 0 || !eyeSceneComposed) return;
        eyeSceneBlitted = true;
        // Isolate the scene without erasing any subsequent stock UI draws.
        if (AimMirrorProbe) ClearOpenXrScreen();
    }

    internal void ApplyEyeCamera(ClientMain client)
    {
        var xr = Device.OpenXr!;
        var camera = client.MainCamera;
        OpenXrEyeView left = xr.Eye(0), right = xr.Eye(1);
        if (OpenXrEye == 0 || !ReferenceEquals(eyeClient, client))
        {
            eyeClient = client;
            camera.CameraMatrix.CopyTo(centreCamera, 0);
            camera.CameraMatrixOrigin.CopyTo(centreOrigin, 0);
            Mat4d.Perspective(centreProjection, camera.Fov,
                (double)platform.WindowSize.Width / platform.WindowSize.Height, camera.ZNear, camera.ZFar);
            (centreEyeX, centreEyeY, centreEyeZ) = (camera.CameraEyePos.X, camera.CameraEyePos.Y, camera.CameraEyePos.Z);
            UpdateEyeRotation(xr.LocalToAnchorRotation, left.Orientation, right.Orientation);
        }

        OpenXrEyeView eye = OpenXrEye == 0 ? left : right;
        // The located pair shares a single predicted display time. Map its midpoint
        // to the game camera anchor, using one rigid transform for both eyes. The
        // compositor still receives the original poses in its own XR reference space.
        Vector3 halfSeparation = (right.Position - left.Position) * .5f;
        Vector3 offset = Vector3.Transform(OpenXrEye == 0 ? -halfSeparation : halfSeparation, eyeToGameRotation);
        Quaternion orientation = Quaternion.Normalize(Quaternion.Concatenate(eye.Orientation, eyeToGameRotation));
        double x = centreEyeX + offset.X, y = centreEyeY + offset.Y, z = centreEyeZ + offset.Z;
        camera.CameraEyePos.Set(x, y, z);
        FillView(camera.CameraMatrix, orientation, x, y, z);
        var origin = client.EntityPlayer.CameraPos;
        FillView(camera.CameraMatrixOrigin, orientation, x - origin.X, y - origin.Y, z - origin.Z);
        for (int index = 0; index < 16; index++) camera.CameraMatrixOriginf[index] = (float)camera.CameraMatrixOrigin[index];
        client.Set3DProjection(camera.ZFar, camera.Fov);
        // Before-stage entity visibility runs before MainRenderLoop's ordinary
        // frustum refresh. It must see this eye, not the previous rendered view.
        client.GlLoadMatrix(camera.CameraMatrix);
        EyeFrustum(client).CalcFrustumEquations(client.EntityPlayer.Pos.AsBlockPos,
            OpenXrConsumerPatches.Perspective(client), camera.CameraMatrix);
        eyeCameraApplied = true;
        // TODO(VR-01): sample poses again near submission, with per-frame owned UBO
        // storage and synchronization; never overwrite matrices already read by the GPU.
    }

    private void UpdateEyeRotation(Quaternion localToAnchor, Quaternion left, Quaternion right)
    {
        if (!referenceReady)
        {
            Quaternion head = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Slerp(left, right, .5f), localToAnchor));
            Vector3 forward = Vector3.Transform(-Vector3.UnitZ, head);
            float yaw;
            // Near vertical, the horizontal forward vector no longer defines a heading.
            if (forward.X * forward.X + forward.Z * forward.Z < .0001f)
            {
                Vector3 rightward = Vector3.Transform(Vector3.UnitX, head);
                yaw = MathF.Atan2(-rightward.Z, rightward.X);
            }
            else yaw = MathF.Atan2(-forward.X, -forward.Z);
            referenceRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -yaw);
            referenceReady = true;
        }

        // Game mouse yaw remains the locomotion/body heading. Physical head pitch
        // and roll come from XR, avoiding the ordinary camera's head-bob rotation.
        var baseView = new Matrix4x4((float)centreOrigin[0], (float)centreOrigin[1], (float)centreOrigin[2], 0,
            (float)centreOrigin[4], (float)centreOrigin[5], (float)centreOrigin[6], 0,
            (float)centreOrigin[8], (float)centreOrigin[9], (float)centreOrigin[10], 0, 0, 0, 0, 1);
        Matrix4x4.Invert(baseView, out var inverse);
        Vector3 bodyForward = Vector3.TransformNormal(-Vector3.UnitZ, inverse);
        bodyForward.Y = 0;
        bodyForward = bodyForward.LengthSquared() > .0001f ? Vector3.Normalize(bodyForward) : -Vector3.UnitZ;
        Quaternion body = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-bodyForward.X, -bodyForward.Z));
        eyeToGameRotation = Quaternion.Normalize(Quaternion.Concatenate(localToAnchor,
            Quaternion.Concatenate(referenceRotation, body)));
    }

    private static void FillView(double[] output, Quaternion orientation, double x, double y, double z)
    {
        Matrix4x4 rotation = Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(orientation));
        // System.Numerics row-vector matrices and the game's column-major arrays
        // have the same linear storage. Keep world translation in double precision.
        output[0] = rotation.M11; output[1] = rotation.M12; output[2] = rotation.M13; output[3] = 0;
        output[4] = rotation.M21; output[5] = rotation.M22; output[6] = rotation.M23; output[7] = 0;
        output[8] = rotation.M31; output[9] = rotation.M32; output[10] = rotation.M33; output[11] = 0;
        output[12] = -(x * output[0] + y * output[4] + z * output[8]);
        output[13] = -(x * output[1] + y * output[5] + z * output[9]);
        output[14] = -(x * output[2] + y * output[6] + z * output[10]);
        output[15] = 1;
    }

    internal void FillEyeProjection(double[] output, double near, double far)
    {
        // The game adapter uses OpenGL [-1,1] depth. The Vulkan shader path already
        // remaps it; copying a native Vulkan [0,1] tutorial matrix here would remap twice.
        var eye = Device.OpenXr!.Eye(OpenXrEye);
        double left = Math.Tan(eye.AngleLeft), right = Math.Tan(eye.AngleRight);
        double bottom = Math.Tan(eye.AngleDown), top = Math.Tan(eye.AngleUp);
        Array.Clear(output);
        output[0] = 2 / (right - left); output[5] = 2 / (top - bottom);
        output[8] = (right + left) / (right - left); output[9] = (top + bottom) / (top - bottom);
        output[10] = -(far + near) / (far - near); output[11] = -1;
        output[14] = -2 * far * near / (far - near);
    }

    private void RestoreEyeCamera()
    {
        if (eyeClient is not { } client) return;
        var camera = client.MainCamera;
        centreCamera.CopyTo(camera.CameraMatrix, 0);
        centreOrigin.CopyTo(camera.CameraMatrixOrigin, 0);
        centreProjection.CopyTo(OpenXrConsumerPatches.Perspective(client), 0);
        if (ReferenceEquals(Temporal.CurrentClient, client)) centreProjection.CopyTo(client.PMatrix.Top, 0);
        for (int index = 0; index < 16; index++) camera.CameraMatrixOriginf[index] = (float)centreOrigin[index];
        camera.CameraEyePos.Set(centreEyeX, centreEyeY, centreEyeZ);
        eyeClient = null;
    }
}
