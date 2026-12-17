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
    private bool obstructed, trackingBlackout;
    private float eyeShade;
    private bool sneakShade;

    private void SetTrackingBlackout(bool blackout)
    {
        trackingBlackout = blackout;
        // Invalid views skip rendering entirely. Latch black for their return.
        if (blackout) eyeShade = 1;
    }

    private void UpdateEyeShade(float elapsed)
    {
        // Never reveal even one frame across a thin wall. Fade only on clearance.
        eyeShade = obstructed || trackingBlackout ? 1 : MathF.Max(0, eyeShade - elapsed / .2f);
    }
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
    private bool stereoWorldRenderedThisFrame;
    private VrMenuPanels? menuPanels;
    internal VrMenuPanels MenuPanels => menuPanels ??= new(Device, Graphics, Input.Input, platform.Logger, VrMenuPanelCatalog.Stock);
    internal void CloseVrDialog(GuiDialog dialog) => menuPanels?.CloseDialog(dialog);
    private bool worldPairComposedThisFrame;
    private readonly double[] centreCamera = new double[16], centreOrigin = new double[16], centreProjection = new double[16];
    private double centreEyeX, centreEyeY, centreEyeZ;
    private readonly RoomScaleVisibility visibility = new();
    private (double X, double Y, double Z) stockEye;
    private bool referenceReady;
    private Quaternion referenceRotation;
    internal Quaternion GameplayHudBodyBasis => Quaternion.Inverse(
        Quaternion.Concatenate(Device.OpenXr!.LocalToAnchorRotation, referenceRotation));
    private Quaternion eyeToGameRotation;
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
            BeginStereoTemporalPair(xr, client, delta);
            worldPairComposedThisFrame = RenderOpenXrWorld(manager, screen, delta, render, hudFixture);
            if (!worldPairComposedThisFrame) xr.DiscardProjection();
            if (!worldPairComposedThisFrame && frontEndPanelRetained && xr.ShouldRender)
            {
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
            MenuPanels.PrepareFrontEnd(screen, (width, height), FrontEndControlDepth(), delta);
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
        sneakShade = false;
        gameplayCrosshair = null;
        gameplayAimInfo = gameplayAimHelp = default;
        gameplayPromptTarget = null;
        gameplayAimInfoMirror = 0;
        MenuPanels.BeginWorldCaptureFrame();
        MenuPanels.BeginGameplayHudFrame();
        var observer = PrepareWorldEyeObserver(hudFixture);
        bool drawDesktopMirror = !Device.SuppressOpenXrDesktopMirror && !Window.RelativeMouseMode;
        CaptureGameplayHudMirror = drawDesktopMirror;
        int dialogMirror = 0;
        VrMenuPanels.Visuals dialogVisuals = default;
        VrMenuPanels.PreparedHud hud = default;
        VrMenuPanels.PreparedHud chat = default;
        VrMenuPanels.PreparedHud minimap = default;
        bool hasDialog = false;
        farOpenXrShadow = default;
        nearOpenXrShadow = default;
        long pairStart = XrRuntime.ProfileTimedRun && !XrRuntime.TimedValidationRequested && Device.OpenXr is SimulatedXrRuntime
            ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        try
        {
            earlyRightCull = default;
            capturedRightTerrain = false;
            Graphics.BeginOpaquePair(this, null);
            for (int eye = 0; eye < 2; eye++)
            {
                OpenXrEye = eye;
                using var eyeComposition = Device.ScopeOpenXrEye(eye, XrRuntime.Projection.World);
                Device.TerrainEyeIndex = eye;
                eyeCameraApplied = eyeSceneBlitted = eyeSceneComposed = false;
                Graphics.Stated.UiImageFramebuffer = 0;
                Device.RedirectDefaultFramebuffer(0);
                SelectEyeRasterTargets(eye);
                BeginStereoEye(eye);
                if (eye == 0 && !Window.RelativeMouseMode) ClearOpenXrScreen();
                Device.SetXrFoveationEye(eye);
                if (timedOpenXrValidation && XrRuntime.ProfileTimedRun)
                {
                    long tested = Performance.PerformanceCounters.OcclusionTests;
                    long culled = Performance.PerformanceCounters.OcclusionCulled;
                    render(manager, eye == 0 ? delta : 0);
                    int adjustment = eye == 0 ? -1 : 1;
                    profileTerrainFrame[eye] = (
                        Performance.PerformanceCounters.OcclusionTests - tested + adjustment * earlyRightCull.Tested,
                        Performance.PerformanceCounters.OcclusionCulled - culled + adjustment * earlyRightCull.Culled);
                }
                else render(manager, eye == 0 ? delta : 0);
                if (Graphics.StereoModsIncomplete(eye))
                {
                    Device.OpenXr!.SuppressFrame("Failed or unmatched mod pass; withholding incomplete stereo pair.");
                    return false;
                }
                if (eye == 1 && !Graphics.FinishRightTerrain())
                {
                    Device.OpenXr!.SuppressFrame("Right terrain pool missing; withholding incomplete stereo pair.");
                    return false;
                }
                Device.SetXrFoveationEye(-1);
                Graphics.ComposeUiTarget();
                if (!AcceptStereoEyeReconstruction()) return false;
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
                bool motionValid = StereoEyeMotionValid();
                stereoPairMotionValid &= motionValid;
                if (composition?.Holding != true)
                {
                    if (Device.OpenXr!.NeedsMotion)
                    {
                        if (!stereoHistoryReusable || Temporal.State.Reset)
                            Device.OpenXr.Depth.ResetMotionHistory();
                        else if (!motionValid) Device.InvalidateOpenXrMotion(eye);
                    }
                    if (eye == 0 && !MenuPanels.TryPrepareMapElevation(mapHeightCapture)) return false;
                    if (eye == 0 && drawDesktopMirror && !MenuPanels.HasWorldPanel)
                        dialogMirror = DrawWorldDialogMirror([]);
                    if (eye == 0 && MenuPanels.HasWorldPanel)
                    {
                        hasDialog = true;
                        bool probeAnchoredMap = observer?.ProbeAnchoredMap == true;
                        if (!MenuPanels.TryPrepareWorldVisuals(eyeClient, mapHeightCapture, out dialogVisuals, out var dialogTextures,
                                probeAnchoredMap)) return false;
                        if (observer != null) ObservePreparedDialog(dialogVisuals, probeAnchoredMap);
                        if (drawDesktopMirror) dialogMirror = DrawWorldDialogMirror(dialogTextures);
                    }
                    // In tracking space the body basis is fixed: the world views already
                    // apply game mouse yaw on top of each tracked eye pose. Applying game
                    // yaw again here would keep the hotbar fixed to the world on a turn.
                    if (eye == 0)
                    {
                        var view = MenuPanels.ResolveHudView(GameplayHudBodyBasis);
                        var layout = MenuPanels.ResolveHudLayout(observer?.Layout);
                        hud = MenuPanels.PrepareGameplayHud(view, layout, observer?.ForceVisible == true,
                            out float hudOpacity);
                        chat = MenuPanels.PreparePassiveChat(view, layout);
                        minimap = MenuPanels.PrepareGameplayMinimap(view, layout, hudOpacity, eyeClient, mapHeightCapture,
                            observer?.Elevation);
                    }
                    var comparison = BeginComparison(eye, hasDialog, !dialogVisuals.Pointer.IsEmpty);
                    var result = MenuPanels.ComposeWorldEye(eye, minimap, hud, chat, GameplayAimForEye(),
                        dialogVisuals, hasDialog, observer);
                    if (result != VrPanelComposer.WorldEyeResult.Composed)
                    {
                        if (result == VrPanelComposer.WorldEyeResult.DialogFailed && dialogMirror != 0)
                            openXrMirrorTexture = dialogMirror;
                        return false;
                    }
                    if (eye == 0) UpdateEyeShade(Device.OpenXr!.FrameDeltaSeconds ?? 0);
                    if (eyeShade > 0 || sneakShade)
                        Device.ShadeWorldEye(eye, eyeShade, sneakShade);
                    if (comparison != null) CaptureComparison(comparison, eye, "after");
                    CaptureStereoTemporalEye(eye, motionValid);
                    eyeComposition.Complete();
                }
                stereoRenderedEyes++;
            }
        }
        catch (XrCompositionException error)
        {
            Device.OpenXr!.SuppressFrame($"OpenXR world composition failed for eye {OpenXrEye}: {error.Message}");
            return false;
        }
        finally
        {
            Graphics.EndOpaquePair();
            if (pairStart != 0 && stereoRenderedEyes == 2)
                RecordSimulatedPair(System.Diagnostics.Stopwatch.GetTimestamp() - pairStart);
            observer?.FinishFrame();
            MenuPanels.FinishWorldCaptureFrame();
            OpenXrEye = -1;
            Temporal.SelectStereoEye(-1);
            Graphics.SelectStereoTaaEye(-1);
            Device.TerrainEyeIndex = -1;
            Device.SetXrFoveationEye(-1);
            Graphics.Stated.UiImageFramebuffer = 0;
            Device.RedirectDefaultFramebuffer(0);
            SelectEyeRasterTargets(0);
            RestoreEyeCamera();
        }
        if (dialogMirror != 0 && composition?.Holding != true)
            openXrMirrorTexture = dialogMirror;
        return composition?.Holding != true;
    }

    internal void CaptureRequestedGameplayMinimap()
    {
        if (!MenuPanels.HasMinimapRequest) return;
        var observer = DialogWorkspaceHarness.Enabled ? worldEyeObserver : null;
        MenuPanels.CaptureRequestedMinimap(MenuPanels.ResolveHudView(GameplayHudBodyBasis),
            MenuPanels.ResolveHudLayout(observer?.Layout), observer?.ForceVisible == true, CaptureGameplayHudMirror);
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
        using var timing = Device.BeginGpuSection("xr_ui_mirror");
        var (width, height) = Device.OpenXr!.EyeExtent(0);
        int source = Device.DefaultColorTextureId;
        Device.SelectOpenXrCompositionScratch(0);
        try
        {
            int mirror = Device.DefaultColorTextureId;
            // The simulated desktop mirror retains GL row order, unlike the acquired eye.
            Device.BlitTextureRectangle(source, 0, 0, mirror, 0, 0, new(0, height, width, 0), new(0, 0, width, height),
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
        if (OpenXrEye >= 0 && eyeCameraApplied)
        {
            if (Device.OpenXr!.NeedsMovement && Temporal.State.ResetReason is
                EnumTemporalResetReason.Teleport or EnumTemporalResetReason.Dimension or EnumTemporalResetReason.WorldLoad)
                Device.OpenXr.Depth.ResetHistory();
            stereoWorldRenderedThisFrame = eyeSceneComposed = true;
        }
    }

    private (float Near, float Far) worldClip;

    internal void PresentWorldScene()
    {
        bool direct = OpenXrEye >= 0 && eyeSceneComposed && composition?.Holding != true;
        if (direct && !Device.ComposingOpenXrEye)
        {
            Device.SetXrFoveationEye(-1);
            Device.BeginOpenXrEye(OpenXrEye);
        }
        if (!Graphics.BlitPrimaryToDefault() || OpenXrEye < 0 || !eyeSceneComposed) return;
        if (direct && Device.WantsProjectionDepth(OpenXrEye))
        {
            int motion = 0;
            if (Device.OpenXr!.NeedsMotion && PrimaryTarget is { } primary)
            {
                int slot = Graphics.FrameState.MotionAttachment;
                if ((uint)slot < (uint)primary.ColorTextureIds.Length) motion = primary.ColorTextureIds[slot];
            }
            Device.CaptureOpenXrWorldDepth(Graphics.WorldDepthForPresentation, worldClip.Near, worldClip.Far, motion);
        }
        eyeSceneBlitted = true;
        worldEyeObserver?.BeforeStockUi();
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
            stockEye = (camera.CameraEyePos.X, camera.CameraEyePos.Y, camera.CameraEyePos.Z);
            (centreEyeX, centreEyeY, centreEyeZ) = stockEye;
            UpdateEyeRotation(xr.LocalToAnchorRotation, left.Orientation, right.Orientation);
            Vector3 eyeRadius = Vector3.Transform((right.Position - left.Position) * .5f, eyeToGameRotation);
            var player = client.EntityPlayer;
            var room = Input.Input.RoomScale;
            bool active = client.IsSingleplayer && player.Alive &&
                player.MountedOn == null && camera.UpdateCameraPos;
            Vector3 tracked = default;
            bool located = room.Observe(active ? player.Pos : null, Input.Input.Frame.Tracking,
                xr.LocalToAnchorRotation, xr.LocalToAnchorTranslation, eyeToGameRotation,
                services.RendererSettings.Settings.VrLeanDistanceCm * .01f, Input.Input.StandingHeight, client.IsPaused);
            sneakShade = active && xr is OpenXrRuntime && player.Controls.Sneak;
            if (located || (active && xr is OpenXrRuntime))
            {
                var view = located ? room.ViewOffset : room.EyeOffset;
                bool lowered = sneakShade && !player.Controls.IsClimbing && !player.Controls.IsFlying &&
                    !player.Controls.FloorSitting;
                centreEyeX = player.CameraPos.X + view.X;
                centreEyeY = player.CameraPos.Y + room.EyeHeight(player.Properties.EyeHeight, lowered)
                    + (view.Y - room.EyeOffset.Y);
                centreEyeZ = player.CameraPos.Z + view.Z;
                if (located) tracked = Vector3.Transform(Input.Input.Frame.Tracking.Head.Position!.Value, eyeToGameRotation);
            }

            if (active)
            {
                var contact = visibility.Observe(client.BlockAccessor, player.Pos, Input.Input.Frame.Tracking.SessionGeneration,
                    player.CameraPos, centreEyeX, centreEyeY, centreEyeZ, eyeRadius);
                obstructed = contact.Head;
            }
            else
            {
                visibility.Reset();
                obstructed = false;
            }
            // Reprojection needs movement of the tracking origin, not head motion.
            if (xr.NeedsMovement)
                xr.Depth.Movement.Record(centreEyeX - tracked.X, centreEyeY - tracked.Y, centreEyeZ - tracked.Z, eyeToGameRotation,
                    TemporalFrameState.TeleportThresholdBlocks);
            rightRaster = null;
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
        worldClip = ((float)camera.ZNear, (float)camera.ZFar);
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
        => FillEyeProjection(output, near, far, OpenXrEye);

    private void FillEyeProjection(double[] output, double near, double far, int index)
    {
        // The game adapter uses OpenGL [-1,1] depth. The Vulkan shader path already
        // remaps it; copying a native Vulkan [0,1] tutorial matrix here would remap twice.
        var eye = Device.OpenXr!.Eye(index);
        double left = Math.Tan(eye.AngleLeft), right = Math.Tan(eye.AngleRight);
        double bottom = Math.Tan(eye.AngleDown), top = Math.Tan(eye.AngleUp);
        Array.Clear(output);
        output[0] = 2 / (right - left); output[5] = 2 / (top - bottom);
        output[8] = (right + left) / (right - left); output[9] = (top + bottom) / (top - bottom);
        output[10] = -(far + near) / (far - near); output[11] = -1;
        output[14] = -2 * far * near / (far - near);
    }

    private readonly double[] rightWorldCamera = new double[16], rightWorldOrigin = new double[16],
        rightWorldPerspective = new double[16];
    private (long Tested, long Culled) earlyRightCull;
    private readonly float[] RightWorldView = new float[16], RightWorldProjection = new float[16];
    private readonly record struct RightRaster(double Near, double Far, double X, double Y, double Z,
        int Width, int Height, Vector2 Jitter);
    private RightRaster? rightRaster;
    private (double X, double Y, double Z) rightPosition;
    private readonly FrustumCulling rightFrustum = new();
    internal VulkanDevice.WorldEyeInputs RightWorld { get; private set; }
    internal int StockTerrainPass(MeshDataPoolManager pool)
    {
        if (!eyeCameraApplied || eyeClient == null || TerrainChunks(eyeClient) is not { } chunks) return -1;
        for (int pass = 0; pass < chunks.poolsByRenderPass.Length; pass++)
            if (chunks.poolsByRenderPass[pass] is { } pools && Array.IndexOf(pools, pool) >= 0) return pass;
        return -1;
    }

    internal bool StockLiquidPool(MeshDataPoolManager pool, int index, out bool last)
    {
        last = false;
        if (!eyeCameraApplied || eyeClient == null || TerrainChunks(eyeClient) is not { } chunks ||
            index >= chunks.textureIds.Length || !ReferenceEquals(chunks.poolsByRenderPass[4][index], pool)) return false;
        last = index + 1 == chunks.textureIds.Length;
        return true;
    }

    private (double X, double Y, double Z) PrepareRightWorldView()
    {
        var client = eyeClient!;
        var camera = client.MainCamera;
        var origin = client.EntityPlayer.CameraPos;
        var phase = Temporal.State.JitterSequencePx;
        Vector2 jitter = StereoTemporalActive && Temporal.State.JitterActive ? new(phase.X, phase.Y) : default;
        var raster = Graphics.EyePlan(1).Raster;
        var key = new RightRaster(camera.ZNear, camera.ZFar, origin.X, origin.Y, origin.Z,
            raster.Width, raster.Height, jitter);
        if (rightRaster == key) return rightPosition;
        var xr = Device.OpenXr!;
        var right = xr.Eye(1);
        var offset = Vector3.Transform((right.Position - xr.Eye(0).Position) * .5f, eyeToGameRotation);
        var orientation = Quaternion.Normalize(Quaternion.Concatenate(right.Orientation, eyeToGameRotation));
        double x = centreEyeX + offset.X, y = centreEyeY + offset.Y, z = centreEyeZ + offset.Z;
        FillView(rightWorldCamera, orientation, x, y, z);
        FillView(rightWorldOrigin, orientation, x - origin.X, y - origin.Y, z - origin.Z);
        FillEyeProjection(rightWorldPerspective, camera.ZNear, camera.ZFar, 1);
        rightFrustum.CalcFrustumEquations(client.EntityPlayer.Pos.AsBlockPos, rightWorldPerspective, rightWorldCamera);
        for (int i = 0; i < 16; i++)
        {
            RightWorldView[i] = (float)rightWorldOrigin[i];
            RightWorldProjection[i] = (float)rightWorldPerspective[i];
        }
        // Predict the right raster without advancing its history or borrowing
        // the left eye's applied offset or raster dimensions.
        RightWorldProjection[8] -= (float)(2.0 * jitter.X / raster.Width);
        RightWorldProjection[9] -= (float)(2.0 * jitter.Y / raster.Height);
        var previous = Temporal.RightBeforeAdvance;
        RightWorld = new(RightWorldView, RightWorldProjection, previous.CameraMatrixOrigin,
            previous.GetProjection(EnumTemporalView.World), jitter);
        rightRaster = key;
        return rightPosition = (x, y, z);
    }

    internal bool PrepareRightEntityView()
    {
        if (!eyeCameraApplied || eyeClient == null || OpenXrEye != 0) return false;
        PrepareRightWorldView();
        return true;
    }

    // IsRendered is still the stock left-eye result here. Do not call BeforeRender
    // speculatively: it can rebuild the mesh and update lighting and visual state.
    internal void ScheduleStockBodies(HashSet<object> candidates)
    {
        if (!PrepareRightEntityView()) return;
        var test = Performance.PerformancePatchSet.Current?.EntityOcclusionCull == true
            ? Device.StereoOcclusion(1).Test : null;
        var captured = test?.Source;
        foreach (var pair in EntityConsumerPatches.Renderers(eyeClient!))
        {
            var renderer = pair.Value;
            var entity = renderer.entity;
            if (!entity.IsRendered || renderer is not Vintagestory.GameContent.EntityShapeRenderer ||
                entity.AnimManager?.Animator == null) continue;
            var pos = entity.Pos;
            if (!rightFrustum.SphereInFrustum((float)pos.X, (float)pos.InternalY, (float)pos.Z, entity.FrustumSphereRadius)) continue;
            if (captured != null && entity is not Vintagestory.API.Common.EntityPlayer &&
                Performance.EntityOcclusionCull.HiddenFrom(entity, captured, rightPosition, test!)) continue;
            candidates.Add(entity);
        }
    }

    internal FrustumCulling BeginPairedTerrain(FrustumCulling left)
    {
        var position = PrepareRightWorldView();
        rightFrustum.ViewDistanceSq = left.ViewDistanceSq;
        rightFrustum.lod0BiasSq = left.lod0BiasSq;
        rightFrustum.lod2BiasSq = left.lod2BiasSq;
        Performance.TerrainOcclusionCull.BeginPair(rightFrustum, Device.StereoOcclusion(1).Test, position);
        return rightFrustum;
    }

    internal void EndPairedTerrain()
    {
        var work = Performance.TerrainOcclusionCull.EndPair();
        earlyRightCull.Tested += work.Tested;
        earlyRightCull.Culled += work.Culled;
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
        camera.CameraEyePos.Set(stockEye.X, stockEye.Y, stockEye.Z);
        eyeClient = null;
    }
}
