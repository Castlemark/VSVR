using VulkanStory.Contracts;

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

    private bool TryDrawHudWithProbe(int eye, VrMenuPanels.PreparedHud minimap, VrMenuPanels.PreparedHud hotbar,
        VrMenuPanels.PreparedHud chat, out HudProbe result)
    {
        HudProbe probe = default;
        bool composed = MenuPanels.TryDrawHud(eye, minimap, hotbar, chat, ObserveHotbar);
        result = probe;
        return composed;

        void ObserveHotbar(bool drawn)
        {
            if (!drawn)
            {
                probe = CaptureHudProbe(eye);
                CaptureHudPriorityWorld(eye, ref probe);
            }
            else
            {
                if (probe.World != null) probe.Hud = ReadGameplayHotbarEye(eye);
                RecordHudArtworkProbe(eye, probe);
            }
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
