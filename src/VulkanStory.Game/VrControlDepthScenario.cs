using System.Numerics;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Common;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal static class VrControlDepthScenario
{
    internal static readonly bool Enabled =
        Environment.GetEnvironmentVariable("VULKANSTORY_MENU_CONTROL_DEPTH_HARNESS") == "1";

    internal static void ValidateLaunch(string gameDirectory)
    {
        var normalGame = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vintagestory");
        if (!OperatingSystem.IsWindows() || !HeadlessHarnessOptions.KeepWindowHidden || !HeadlessHarnessOptions.Stereo ||
            HeadlessHarnessOptions.FrameDirectory == null || HeadlessHarnessOptions.Scenario != null ||
            HeadlessHarnessOptions.CommandScriptPath != null || DialogWorkspaceHarness.Enabled ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory)), normalGame, StringComparison.OrdinalIgnoreCase) ||
            Environment.GetCommandLineArgs() is not [_, "--logPath", _])
            throw new InvalidOperationException("Menu control depth requires hidden simulated stereo in the normal client, with only --logPath.");
    }

    internal static MethodInfo SaveMethod =>
        AccessTools.DeclaredMethod(typeof(SettingsBase), nameof(SettingsBase.Save), [typeof(bool)]);

    internal static void InstallSaveGuard(Harmony harmony) =>
        harmony.Patch(SaveMethod, prefix: new HarmonyMethod(typeof(VrControlDepthScenario), nameof(SuppressSave)));

    private static bool SuppressSave(ref bool __result)
    {
        if (!Enabled || !RuntimeBootstrap.IsActive) return true;
        __result = true;
        return false;
    }
}

internal sealed partial class VrMenuPanels
{
    private static readonly string[] ControlStages =
        ["off", "disabled", "hover", "pressed", "held-outside", "tracking-lost", "rearm", "press-again", "stock-action"];
    private int controlScenarioStage, stockActions;
    private GuiElementTextButton? scenarioButton;
    private Vector2 scenarioPixel;
    private Vector3? scenarioMarker;
    private readonly double[] scenarioEyeShift = new double[2];
    private double hoverDisparity;
    internal List<object> ControlDepthScenarioChecks { get; } = [];
    internal bool ControlDepthScenarioOptIn => controlScenarioStage > 0;
    internal bool ControlDepthScenarioComplete => dropdownScenarioStage == DropdownStages.Length;

    private bool TrySampleControlDepthScenario(GuiScreen screen, GameInputBridge.MenuTarget target, VrMenuPanelGeometry panel)
    {
        if (!VrControlDepthScenario.Enabled || ControlDepthScenarioComplete) return false;
        if (controlScenarioStage == ControlStages.Length) return SampleDropdownScenario(target, panel);
        if (scenarioButton == null)
        {
            if (target.Primary is not { Composed: true } primary ||
                primary.GetElement("settings") is not GuiElementTextButton button || button.Bounds.OuterWidth <= 0 ||
                screen.GetType().Name == "GuiScreenSettings") return false;
            scenarioButton = button;
            var callback = AccessTools.DeclaredField(typeof(GuiElementTextButton), "onClick");
            var stock = (ActionConsumable)callback.GetValue(button)!;
            callback.SetValue(button, (ActionConsumable)(() => { stockActions++; return stock(); }));
        }

        var bounds = scenarioButton.Bounds;
        scenarioPixel = new((float)(bounds.renderX + bounds.OuterWidth * .5), (float)(bounds.renderY + bounds.OuterHeight * .5));
        if (controlScenarioStage == 1) scenarioButton.Enabled = false;
        if (controlScenarioStage == 2) scenarioButton.Enabled = true;
        Vector2 pixel = controlScenarioStage == 4 ? scenarioPixel with { X = (float)(bounds.renderX + bounds.OuterWidth + 8) } : scenarioPixel;
        if (Xr is SimulatedXrRuntime simulated)
        {
            var center = panel.SurfacePoint(scenarioPixel.X / panel.Extent.Width, .5f) + panel.Offset;
            simulated.SetHeadYaw(MathF.Atan2(-center.X, -center.Z));
        }
        input.ObserveMenuXrFocus(true);
        menuRay = input.UpdateMenuPointer(target, controlScenarioStage == 5 ? null : PixelAim(panel, pixel),
            panel, controlScenarioStage is 3 or 4 or 5 or 7 ? 1f : 0f);
        if (controlScenarioStage == 0) scenarioMarker = menuRay?.Hit;
        if (controlScenarioStage is 1 or 2 or 3 or 6 or 7 &&
            (scenarioMarker == null || menuRay?.Hit is not { } marker || Vector3.Distance(marker, scenarioMarker.Value) > .0001f))
            throw new InvalidOperationException("The Menu Pointer moved at the same stock raster target.");
        if (controlScenarioStage == 8 && (stockActions != 1 || new GameGuiBindings().CurrentScreen?.GetType().Name != "GuiScreenSettings"))
            throw new InvalidOperationException($"Expected one stock Settings action; observed {stockActions}.");
        return true;
    }

    private void RecordControlDepthEye(int eye, Visuals visuals)
    {
        if (!VrControlDepthScenario.Enabled || scenarioButton == null || ControlDepthScenarioComplete) return;
        if (controlScenarioStage == ControlStages.Length)
        {
            RecordDropdownScenarioEye(eye, visuals);
            return;
        }
        string stage = ControlStages[controlScenarioStage];
        var expected = controlScenarioStage switch
        {
            2 or 6 => VrControlDepth.Hover,
            3 or 4 or 7 => VrControlDepth.Pressed,
            _ => VrControlDepth.Flat,
        };
        bool separated = visuals.Panels.Length == 3;
        if (separated != (expected != VrControlDepth.Flat) || separated && controlDepth != expected ||
            controlScenarioStage < 8 && stockActions != 0 || controlScenarioStage == 5 && menuRay != null)
            throw new InvalidOperationException($"Unexpected Menu Panel control or input state at {stage}.");

        var image = Device.ReadTextureForParity(Device.DefaultColorTextureId)
            ?? throw new InvalidOperationException("Could not read the composed eye.");
        string path = Path.Combine(HeadlessHarnessOptions.FrameDirectory!, $"{stage}-eye{eye}.ppm");
        if (!HeadlessHarnessOptions.WriteFrame(path, image.Width, image.Height, image.Bytes!, bgra: false))
            throw new InvalidOperationException("Could not write " + path);

        // Measure the actual projected layer's silhouette against the same stock
        // draw on the panel mesh. Render to scratch; do not touch the submitted eyes.
        scenarioEyeShift[eye] = separated
            ? AlphaCenter(visuals.Panels[1]) - AlphaCenter(visuals.Panels[1] with { Mesh = visuals.Panels[0].Mesh })
            : 0;
        if (eye == 0) return;
        double disparity = scenarioEyeShift[0] - scenarioEyeShift[1];
        if (expected == VrControlDepth.Hover)
        {
            if (disparity <= .00005) throw new InvalidOperationException("Hover did not produce stereo disparity.");
            hoverDisparity = disparity;
        }
        // The small residual press depth can rasterize to the same silhouette as flat.
        // Require visible depression from hover, not a separately visible lift on press.
        double halfPixel = .5 / image.Width;
        if (expected == VrControlDepth.Pressed &&
            (disparity < -halfPixel || hoverDisparity - disparity < halfPixel))
            throw new InvalidOperationException($"Press did not reduce the lifted button's stereo disparity at {stage}: " +
                $"pressed={disparity:G9}, hover={hoverDisparity:G9}, " +
                $"left={scenarioEyeShift[0]:G9}, right={scenarioEyeShift[1]:G9}.");
        ControlDepthScenarioChecks.Add(new
        {
            stage, stockActions, separated, leftShift = scenarioEyeShift[0], rightShift = scenarioEyeShift[1], disparity
        });
        controlScenarioStage++;
        return;

        double AlphaCenter(VulkanDevice.MenuSurface surface)
        {
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                Device.DrawMenuProjection(eye, [surface], Vector4.Zero, frontEndGeometry.Anchor);
                var capture = Device.ReadTextureForParity(Device.DefaultColorTextureId)
                    ?? throw new InvalidOperationException("Could not read the projected control.");
                var bytes = capture.Bytes!;
                long xSum = 0, alphaSum = 0;
                for (int i = 3, pixel = 0; i < bytes.Length; i += 4, pixel++)
                {
                    alphaSum += bytes[i];
                    xSum += (long)bytes[i] * (pixel % capture.Width);
                }
                if (alphaSum == 0) throw new InvalidOperationException("The stock button draw was empty.");
                return (double)xSum / alphaSum / capture.Width;
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }
        }
    }
}

internal sealed partial class GameRenderSession
{
    private void FinishControlDepthScenario(string? error, bool requestExit = true)
    {
        headlessDone = true;
        menuPanels?.RestoreDropdownScenario();
        var directory = HeadlessHarnessOptions.FrameDirectory!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "menu-control-depth-result.json"), JsonSerializer.Serialize(new
        {
            pass = error == null, error, checks = menuPanels?.ControlDepthScenarioChecks
        }, new JsonSerializerOptions { WriteIndented = true }));
        if (requestExit) Input.RequestWindowExit();
    }
}
