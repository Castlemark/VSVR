using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private readonly record struct HudFixture(bool Enabled, VrMenuPanels.HudLayout? Layout, bool ForceVisible);

    private HudFixture ConfigureHudFixture()
    {
        bool framedRoute = GameplayHotbarItemDepthHarness || GameplaySurvivalMeterHarness || GameplayHudPriorityHarness;
        if (!GameplayHotbarHarness && !framedRoute) return default;

        VrMenuPanels.HudLayout? layout = null;
        // These scenarios need the complete row in view at the stock camera pose.
        if (framedRoute || hotbarStep < HotbarStep.FixedLayout)
            layout = new(.74f, .8f, .8f * MathF.Tan(20f * (MathF.PI / 180)), .8f);
        else
        {
            MenuPanels.DepthSettings = MenuPanels.DepthSettings with
            {
                VrHudDistanceCm = hotbarStep == HotbarStep.Farther ? 80 : unsetHudDistanceCm,
                VrPanelThicknessCm = hotbarStep == HotbarStep.FixedLayout ? 4 :
                    hotbarStep == HotbarStep.NoBacking ? 0 : MenuPanels.DepthSettings.VrPanelThicknessCm
            };
        }

        if (framedRoute)
            MenuPanels.DepthSettings = MenuPanels.DepthSettings with
            {
                VrPanelRaiseCm = 2.6f,
                VrPanelRecessCm = 2.6f,
                VrItemLiftCm = GameplayHotbarItemDepthHarness && hotbarDepthStep == HotbarDepthStep.ZeroLift ? 0 : 5
            };
        return new(true, layout, !TestingHudGaze);
    }

    private struct HudProbe
    {
        internal TextureCaptureData? Survival, Hotbar, World, Hud;
    }

    private WorldEyeObserver? worldEyeObserver;

    private WorldEyeObserver? PrepareWorldEyeObserver(HudFixture fixture)
    {
        if (!DialogWorkspaceHarness.Enabled) return null;
        var observer = worldEyeObserver ??= new(this);
        observer.Reset(fixture);
        return observer;
    }

    private sealed class WorldEyeObserver(GameRenderSession session) : VrPanelComposer.IWorldEyeObserver
    {
        private HudFixture fixture;
        private HudProbe probe;
        private TextureCaptureData? beforeDialog;
        private VrMenuPanels.EquipmentEyeProbe? equipment;

        internal bool ProbeAnchoredMap { get; private set; }
        internal VrMenuPanels.HudLayout? Layout { get; private set; }
        internal bool ForceVisible => fixture.ForceVisible;
        internal bool ShowCrosshair => GameplayCrosshairHarness || session.MinimapDepthProbe;
        internal bool ForceDesktopMirror => session.AimMirrorProbe;
        internal Func<int, int, ushort[]?>? Elevation => session.MinimapScenarioElevation;

        internal void Reset(HudFixture next)
        {
            fixture = next;
            ProbeAnchoredMap = MapReliefHarness && session.workspaceStage == WorkspaceScenario.MapPan;
            if (ProbeAnchoredMap) session.pendingMapDepthFrame = null;
            Layout = MinimapHarness && !session.MinimapGazeIndependenceProbe ? MinimapHotbarFixture : fixture.Layout;
            probe = default;
            beforeDialog = null;
            equipment = null;
        }

        public void BeforeHud(int eye)
        {
            if (session.MinimapArtworkProbe)
                session.Device.ClearNativeColor(PassDeclaration.DefaultFramebuffer, 0, 0, 0, 0, 1);
        }

        public void ObserveHotbar(int eye, bool drawn)
        {
            if (!fixture.Enabled) return;
            if (!drawn)
            {
                probe = session.CaptureHudProbe(eye);
                session.CaptureHudPriorityWorld(eye, ref probe);
            }
            else
            {
                if (probe.World != null) probe.Hud = session.ReadGameplayHotbarEye(eye);
                session.RecordHudArtworkProbe(eye, probe);
            }
        }

        public void BeforeAim(int eye)
        {
            if (GameplayCrosshairHarness && !session.AimMirrorProbe) session.BackCrosshairScenarioEye();
        }

        internal void BeforeStockUi()
        {
            // Isolate the scene before stock UI can add flat artwork.
            if (session.AimMirrorProbe) session.ClearOpenXrScreen();
        }

        internal void FinishFrame()
        {
            if (GameplayCrosshairHarness || session.MinimapDepthProbe) session.RestoreCrosshairSelection();
        }

        public void BeforeDialog(int eye, VrMenuPanels.Visuals visuals)
        {
            beforeDialog = session.CaptureCharacterEyeBeforePanel();
            equipment = session.CaptureEquipmentEyeReferences(eye, visuals);
        }

        public void AfterDialog(int eye, VrMenuPanels.Visuals visuals)
        {
            session.MenuPanels.RecordPauseSliderEye(eye, visuals);
            session.VerifyEquipmentComposedEye(eye, equipment);
            if (MapReliefHarness) DialogWorkspaceMapTrace.RecordEye(eye, visuals.Panels);
            if (beforeDialog != null) session.CaptureCharacterEyeAfterPanel(eye, beforeDialog);
            beforeDialog = null;
            equipment = null;
        }

        public void AfterEye(int eye)
        {
            session.ObserveComposedWorldEye(eye, fixture, probe);
            probe = default;
        }
    }

    private HudProbe CaptureHudProbe(int eye) => new()
    {
        Survival = CaptureSurvivalMeterEyeBefore(),
        Hotbar = CaptureGameplayHotbarEye(eye)
    };

    private void CaptureHudPriorityWorld(int eye, ref HudProbe probe)
    {
        OccludeGameplayHotbarForHarness();
        if (SampleHudPriorityWorld) probe.World = ReadGameplayHotbarEye(eye);
    }

    private void RecordHudArtworkProbe(int eye, HudProbe probe)
    {
        if (probe.Hotbar is { } hotbar) RecordGameplayHotbarEye(eye, hotbar);
        if (probe.Survival is { } survival) RecordSurvivalMeterEye(eye, survival);
    }

    private void RecordHudPriorityProbe(int eye, HudProbe probe)
    {
        if (probe.World is { } world && probe.Hud is { } hud) RecordHudPriorityEye(eye, world, hud);
    }
}
