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
        if (controlScenarioStage is 7 or 8)
            pixel.Y = (float)(bounds.renderY + bounds.OuterHeight + 1);
        if (Xr is SimulatedXrRuntime simulated)
        {
            var center = panel.SurfacePoint(scenarioPixel.X / panel.Extent.Width, .5f) + panel.Offset;
            simulated.SetHeadYaw(MathF.Atan2(-center.X, -center.Z));
        }
        input.ObserveMenuXrFocus(true);
        menuRay = UpdateMenuPointer(target, controlScenarioStage == 5 ? null : PixelAim(panel, pixel),
            panel, controlScenarioStage is 3 or 4 or 5 or 7 ? 1f : 0f);
        if (controlScenarioStage == 0) scenarioMarker = menuRay?.Hit;
        if (controlScenarioStage == 1 &&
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

        var artwork = separated ? visuals.Panels[frontEndControlPose.PreserveForeground ? 1 : 2] : default;
        // Walls stay attached to the panel, so only the face measures hover and press travel.
        var face = separated ? artwork with
        {
            Mesh = GetMesh(ref controlScenarioFaceMesh, frontEndGeometry.ForControl(frontEndControlPose.Pivot),
                controlDepth),
            WallSupport = null
        } : default;
        byte[]? facePixels = separated ? ReadControl(face) : null;
        scenarioEyeShift[eye] = facePixels != null
            ? AlphaCenter(facePixels, image.Width) -
                AlphaCenter(ReadControl(face with { Mesh = visuals.Panels[0].Mesh, Model = visuals.Panels[0].Model }),
                    image.Width)
            : 0;
        if (controlScenarioStage == 2)
        {
            // A face scaled up toward the viewer can hide its own walls from both eyes.
            var wallProbe = frontEndControlPose with { HoverGrowth = 0, Yaw = .25f };
            var model = wallProbe.Transform(frontEndGeometry) * frontEndGeometry.PanelTransform;
            var walled = ReadControl(artwork with { Model = model });
            var unwalled = ReadControl(face with { Model = model });
            int wallPixels = 0;
            for (int i = 3; i < walled.Length; i += 4)
                if (walled[i] > 127 && unwalled[i] == 0) wallPixels++;
            if (wallPixels < 10)
                throw new InvalidOperationException($"Eye {eye}: expected visible control walls, got {wallPixels} pixels.");
            VerifyRaisedPointer(visuals.Pointer);
            VerifyShadow(artwork);
            VerifyControlOverlapsFlatNeighbor(visuals.Panels);
        }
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

        void VerifyRaisedPointer(ReadOnlySpan<VulkanDevice.MenuSurface> pointer)
        {
            if (pointer.Length != 2 || pointer[0].Model is not { } beam || pointer[1].Model is not { } marker ||
                menuRay?.FlatHit is not { } flat)
                throw new InvalidOperationException("The hovered control must show both the ray and its marker.");
            var tip = Vector3.Transform(Vector3.UnitZ, beam);
            float raisedDistance = Vector3.Distance(tip, flat);
            if (raisedDistance < .025f || Vector3.Distance(marker.Translation, tip) > .012f)
                throw new InvalidOperationException($"Eye {eye}: the pointer did not land on the visibly lifted button.");
            var clip = Vector4.Transform(new Vector4(marker.Translation, 1),
                VulkanDevice.MenuViewProjection(Xr.MenuEye(eye), frontEndGeometry.Anchor));
            int x = (int)((clip.X / clip.W + 1) * .5f * image.Width);
            int y = (int)((clip.Y / clip.W + 1) * .5f * image.Height);
            var core = VulkanDevice.OpenXrMarkerCore;
            for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                if (x + dx < 0 || x + dx >= image.Width || y + dy < 0 || y + dy >= image.Height) continue;
                int i = ((y + dy) * image.Width + x + dx) * 4;
                if (image.Bytes![i] == core.R && image.Bytes[i + 1] == core.G && image.Bytes[i + 2] == core.B) return;
            }
            throw new InvalidOperationException($"Eye {eye}: the marker was not visible at the projected ray tip.");
        }

        void VerifyControlOverlapsFlatNeighbor(ReadOnlySpan<VulkanDevice.MenuSurface> layers)
        {
            int raisedIndex = layers[1].Shadow != null ? 1 : 2;
            var raised = layers[raisedIndex];
            // An opaque flat neighbor covers the raised button's projected area.
            var neighbor = layers[3 - raisedIndex] with { Texture = raised.Texture, Opaque = true };
            var pair = raisedIndex == 1 ? new[] { raised, neighbor } : new[] { neighbor, raised };
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                var button = Read([raised]);
                var flat = Read([neighbor]);
                var overlap = Read(pair);
                int coveredPixels = 0;
                for (int i = 0; i < button.Length; i += 4)
                {
                    if (button[i + 3] != 255 || button[i] == flat[i] && button[i + 1] == flat[i + 1] &&
                        button[i + 2] == flat[i + 2]) continue;
                    coveredPixels++;
                    if (button[i] != overlap[i] || button[i + 1] != overlap[i + 1] || button[i + 2] != overlap[i + 2])
                        throw new InvalidOperationException($"Eye {eye}: the flat neighbor covers raised button artwork.");
                }
                if (coveredPixels < 8) throw new InvalidOperationException($"Eye {eye}: invalid overlap fixture.");
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }

            byte[] Read(VulkanDevice.MenuSurface[] surfaces)
            {
                Device.DrawMenuProjection(eye, surfaces, Vector4.Zero, frontEndGeometry.Anchor);
                return Device.ReadTextureForParity(Device.DefaultColorTextureId)?.Bytes
                    ?? throw new InvalidOperationException("Could not read the control overlap probe.");
            }
        }

        void VerifyShadow(VulkanDevice.MenuSurface surface)
        {
            if (surface.Shadow == null) throw new InvalidOperationException("The hovered control has no shadow.");
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                var unshadowed = ReadControl(drawShadows: false);
                var shadowed = ReadControl(drawShadows: true);
                int darkened = 0, feathered = 0, unchangedInk = 0;
                for (int i = 0; i < unshadowed.Length; i += 4)
                {
                    if (unshadowed[i] == 255 && unshadowed[i + 1] == 255 && unshadowed[i + 2] == 255)
                    {
                        int darkness = 255 - shadowed[i];
                        if (darkness >= 20) darkened++;
                        else if (darkness >= 2) feathered++;
                    }
                    else if (unshadowed[i] == shadowed[i] && unshadowed[i + 1] == shadowed[i + 1] &&
                        unshadowed[i + 2] == shadowed[i + 2])
                        unchangedInk++;
                }
                if (darkened < 8 || feathered < 8 || unchangedInk < 8)
                    throw new InvalidOperationException($"Eye {eye}: expected a soft shadow behind the control; " +
                        $"darkened={darkened}, feathered={feathered}, unchangedInk={unchangedInk}.");
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }

            byte[] ReadControl(bool drawShadows)
            {
                Device.DrawMenuProjection(eye, [surface], Vector4.One, frontEndGeometry.Anchor, drawShadows);
                return Device.ReadTextureForParity(Device.DefaultColorTextureId)?.Bytes
                    ?? throw new InvalidOperationException("Could not read the shadow probe.");
            }
        }

        byte[] ReadControl(VulkanDevice.MenuSurface surface)
        {
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                Device.DrawMenuProjection(eye, [surface], Vector4.Zero, frontEndGeometry.Anchor);
                return Device.ReadTextureForParity(Device.DefaultColorTextureId)?.Bytes
                    ?? throw new InvalidOperationException("Could not read the projected control.");
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }
        }

        static double AlphaCenter(byte[] bytes, int width)
        {
            long xSum = 0, alphaSum = 0;
            for (int i = 3, pixel = 0; i < bytes.Length; i += 4, pixel++)
            {
                alphaSum += bytes[i];
                xSum += (long)bytes[i] * (pixel % width);
            }
            if (alphaSum == 0) throw new InvalidOperationException("The stock button draw was empty.");
            return (double)xSum / alphaSum / width;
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
