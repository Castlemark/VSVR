using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private GuiElementTextButton? workspaceDepthSettings;
    private Vector3 coveredButtonRay;
    private double workspaceHoverDisparity;
    private (int Count, int Left, int Top, int Right, int Bottom) workspaceCustomMarker;

    private bool WorkspaceControlDepthScenario =>
        workspaceStage is >= WorkspaceScenario.DepthFixture and <= WorkspaceScenario.DepthClear;

    private void PrepareWorkspaceControlDepth(ClientMain world)
    {
        switch (workspaceStage)
        {
            case WorkspaceScenario.DepthFixture:
                OpenRowFixture(world, 0, withButton: true, withDepthCases: true);
                break;
            case WorkspaceScenario.DepthFixtureHover:
                SampleFixture("gesture", 0);
                break;
            case WorkspaceScenario.DepthFixturePress:
            case WorkspaceScenario.DepthReplacePress:
                SampleFixture("gesture", 1);
                break;
            case WorkspaceScenario.DepthFixtureRelease:
            case WorkspaceScenario.DepthReplaceRelease:
                SampleFixture("gesture", 0);
                break;
            case WorkspaceScenario.DepthDisabled:
                SampleFixture("disabled", 0, 1, 0);
                break;
            case WorkspaceScenario.DepthClipped:
                SampleFixture("clipped", 0, 1, 0);
                break;
            case WorkspaceScenario.DepthClipVisible:
                SampleFixture("partial", 0);
                break;
            case WorkspaceScenario.DepthCustom:
                SampleFixture("custom", 0, 1, 0);
                break;
            case WorkspaceScenario.DepthReplace:
                rowFixtures[0].ComposeArtwork(200, 125);
                SampleFixture("gesture", 1);
                break;
            case WorkspaceScenario.DepthPause:
                coveredButtonRay = MenuPanels.WorkspaceControlRayForHarness(rowFixtures[0], rowFixtures[0].Button);
                MenuPanels.SampleWorkspaceControlForHarness(world, rowFixtures[0], rowFixtures[0].Button, 0, 1);
                workspacePause = FindScenarioPauseMenu(world);
                Require(workspacePause.TryOpen(), "Could not open stock Pause over the fixture.");
                break;
            case WorkspaceScenario.DepthCovered:
                MenuPanels.QueueWorkspaceRaySamplesForHarness(coveredButtonRay, 0);
                break;
            case WorkspaceScenario.DepthPauseHover:
                var action = AccessTools.FieldRefAccess<GuiElementTextButton, ActionConsumable>("onClick");
                var controls = AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("interactiveElements");
                workspaceDepthSettings = controls(workspacePause!.SingleComposer).Values.OfType<GuiElementTextButton>()
                    .Single(item => action(item)?.Method.Name == "OpenSettingsMenu");
                MenuPanels.QueueWorkspaceControlSampleForHarness(workspacePause, workspaceDepthSettings, 0);
                break;
            case WorkspaceScenario.DepthPausePress:
            case WorkspaceScenario.DepthPauseRelease:
                MenuPanels.QueueWorkspaceControlSampleForHarness(workspacePause!, workspaceDepthSettings!,
                    workspaceStage == WorkspaceScenario.DepthPausePress ? 1 : 0);
                break;
            case WorkspaceScenario.DepthClear:
                Require(workspacePause!.OnEscapePressed(), "Could not close the stock Settings page.");
                ClearRowFixtures(world);
                break;
        }

        void SampleFixture(string key, params float[] triggers) =>
            MenuPanels.QueueWorkspaceControlSampleForHarness(rowFixtures[0], rowFixtures[0].SingleComposer.GetElement(key), triggers);
    }

    private object ObserveWorkspaceControlDepth()
    {
        var (owner, depth, leftShift, rightShift) = MenuPanels.WorldControlDepthForHarness;
        double disparity = leftShift - rightShift;
        switch (workspaceStage)
        {
            case WorkspaceScenario.DepthFixture:
                workspaceCustomMarker = MenuPanels.WorkspaceCustomArtworkMarkerForHarness(rowFixtures[0]);
                Require(workspaceCustomMarker.Count > 0, "The flat fixture did not render its custom artwork marker.");
                break;
            case WorkspaceScenario.DepthFixtureHover:
            case WorkspaceScenario.DepthPauseHover:
                Require(depth == VrControlDepth.Hover && disparity > .00005,
                    $"Expected stereo hover lift, observed {depth}, disparity={disparity:G6}.");
                workspaceHoverDisparity = disparity;
                break;
            case WorkspaceScenario.DepthFixturePress:
            case WorkspaceScenario.DepthReplacePress:
            case WorkspaceScenario.DepthPausePress:
                Require(depth == VrControlDepth.Pressed && disparity >= -.5 / 3504 &&
                    workspaceHoverDisparity - disparity >= .5 / 3504,
                    $"Expected stereo depression, observed {depth}, disparity={disparity:G6}.");
                break;
            case WorkspaceScenario.DepthDisabled:
            case WorkspaceScenario.DepthClipped:
            case WorkspaceScenario.DepthClipVisible:
            case WorkspaceScenario.DepthCustom:
            case WorkspaceScenario.DepthReplace:
                Require(depth == VrControlDepth.Flat, $"{workspaceStage} unexpectedly separated a control.");
                if (workspaceStage == WorkspaceScenario.DepthCustom)
                {
                    var marker = MenuPanels.WorkspaceCustomArtworkMarkerForHarness(rowFixtures[0]);
                    Require(marker == workspaceCustomMarker,
                        $"Custom artwork changed on activation: flat={workspaceCustomMarker}, activated={marker}.");
                }
                break;
            case WorkspaceScenario.DepthReplaceRelease:
                Require(depth != VrControlDepth.Pressed, "The replacement inherited the detached button's press.");
                break;
            case WorkspaceScenario.DepthCovered:
                Require(!ReferenceEquals(owner, rowFixtures[0]) && rowFixtures[0].IsOpened() &&
                    MenuPanels.WorkspaceCaptureCountForHarness == 1, "The covered fixture rendered through Pause.");
                break;
            case WorkspaceScenario.DepthPauseRelease:
                Require(workspacePause!.IsOpened() && workspacePause.SingleComposer.DialogName != "escapemenu" &&
                    depth == VrControlDepth.Flat, "Stock Pause did not open Settings cleanly on release.");
                break;
            case WorkspaceScenario.DepthClear:
                Require(!MenuPanels.HasWorldPanel, "A depth surface survived dialog closure.");
                break;
        }

        int fixtureClicks = rowFixtures.Count == 0 ? 0 : rowFixtures[0].Clicks;
        int customClicks = rowFixtures.Count == 0 ? 0 : rowFixtures[0].CustomClicks;
        if (rowFixtures.Count != 0)
        {
            Require(fixtureClicks == (workspaceStage >= WorkspaceScenario.DepthFixtureRelease ? 1 : 0),
                $"Unexpected stock-button callback count: {fixtureClicks}.");
            Require(customClicks == (workspaceStage >= WorkspaceScenario.DepthCustom ? 1 : 0),
                $"Unexpected custom-button callback count: {customClicks}.");
        }
        return new { depth = depth.ToString(), leftShift, rightShift, disparity, fixtureClicks, customClicks };
    }
}

internal sealed partial class VrMenuPanels
{
    private readonly double[] worldControlEyeShift = new double[2];

    internal (GuiDialog? Owner, VrControlDepth Depth, double Left, double Right) WorldControlDepthForHarness =>
        worldControl is WorldWidgetCapture button
            ? (button.Dialog, button.Pose.Depth, worldControlEyeShift[0], worldControlEyeShift[1])
            : (null, VrControlDepth.Flat, 0, 0);

    internal Vector3 WorkspaceControlRayForHarness(GuiDialog dialog, GuiElement button, Vector2 offset = default)
    {
        var panel = workspace.GeometryFor(dialog)!.Value;
        var pixel = ControlCenter(button) + offset;
        var aim = Vector3.Transform(panel.SurfacePoint(pixel.X / panel.Extent.Width,
            pixel.Y / panel.Extent.Height), panel.PanelTransform);
        return Vector3.Normalize(Vector3.Transform(aim, panel.Anchor.Heading) + panel.Anchor.Position);
    }

    internal (int Count, int Left, int Top, int Right, int Bottom) WorkspaceCustomArtworkMarkerForHarness(GuiDialog dialog)
    {
        var marker = Scan(CapturedDialogTexture(dialog));
        if (marker.Count > 0 || !dialogShelfLayers.TryGetValue(dialog, out var draw)) return marker;
        foreach (var layer in draw.Layers)
        {
            if (layer.Widget != null || layer.Grid != null) continue;
            marker = Scan(layer.Texture);
            if (marker.Count > 0) return marker;
        }
        return marker;
    }

    private (int Count, int Left, int Top, int Right, int Bottom) Scan(int texture)
    {
        var image = Device.ReadTextureForParity(texture)
            ?? throw new InvalidOperationException("Could not read the flat dialog capture.");
        var bytes = image.Bytes!;
        int pixels = 0, left = image.Width, top = image.Height, right = -1, bottom = -1;
        for (int i = 0; i < bytes.Length; i += 4)
        {
            if (bytes[i] <= 245 || bytes[i + 1] >= 10 || bytes[i + 2] <= 245 || bytes[i + 3] <= 245) continue;
            int x = i / 4 % image.Width, y = i / 4 / image.Width;
            pixels++;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }
        return (pixels, left, top, right, bottom);
    }

    private readonly int[] stockMotionEyePixels = new int[2];

    internal void RecordWorldControlDepth(Visuals visuals, bool verifyForeground, bool verifyMotion = false)
    {
        if (worldControl is not WorldWidgetCapture widget) return;
        var anchor = visuals.Anchor;
        for (int i = 1; i < visuals.Panels.Length; i++)
        {
            var control = visuals.Panels[i];
            if (control.Texture != widget.Texture) continue;
            for (int eye = 0; eye < 2; eye++)
            {
                worldControlEyeShift[eye] = AlphaCenter(eye, control) -
                    AlphaCenter(eye, control with { Mesh = visuals.Panels[i - 1].Mesh, Model = visuals.Panels[i - 1].Model,
                        WallSupport = null });
                if (verifyMotion)
                {
                    stockMotionEyePixels[eye] = 0;
                    if (widget.Pose is { Pitch: not 0 } or { Yaw: not 0 })
                    {
                        var animated = Project(eye, [control]).Bytes!;
                        var neutral = Project(eye, [control with { Model = visuals.Panels[i - 1].Model }]).Bytes!;
                        for (int p = 3; p < animated.Length; p += 4)
                            if (Math.Abs(animated[p] - neutral[p]) > 4) stockMotionEyePixels[eye]++;
                    }
                }
                if (!verifyForeground) continue;
                var foreground = visuals.Panels[widget.Pose.PreserveForeground ? i + 1 : i - 1];
                int expected = GreenPixels(Project(eye, [foreground]));
                int composed = GreenPixels(Project(eye, visuals.Panels));
                if (expected < 10 || composed != expected)
                    throw new InvalidOperationException($"Eye {eye}: the authored overlay did not cover the lifted stock button.");
            }
            return;
        }
        throw new InvalidOperationException("Captured control was not submitted with its dialog.");

        double AlphaCenter(int eye, VulkanDevice.MenuSurface surface)
        {
            var image = Project(eye, [surface]);
            var bytes = image.Bytes!;
            long xSum = 0, alphaSum = 0;
            for (int i = 3, pixel = 0; i < bytes.Length; i += 4, pixel++)
            {
                alphaSum += bytes[i];
                xSum += (long)bytes[i] * (pixel % image.Width);
            }
            if (alphaSum == 0) throw new InvalidOperationException("The world button draw was empty.");
            return (double)xSum / alphaSum / image.Width;
        }

        TextureCaptureData Project(int eye, ReadOnlySpan<VulkanDevice.MenuSurface> surfaces)
        {
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                Device.DrawMenuProjection(eye, surfaces, Vector4.Zero, anchor);
                return Device.ReadTextureForParity(Device.DefaultColorTextureId)
                    ?? throw new InvalidOperationException("Could not read the projected world button.");
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }
        }

        static int GreenPixels(TextureCaptureData image)
        {
            var bytes = image.Bytes!;
            int count = 0;
            for (int i = 0; i < bytes.Length; i += 4)
                if (bytes[i] < 2 && bytes[i + 1] > 253 && bytes[i + 2] < 2 && bytes[i + 3] > 253) count++;
            return count;
        }
    }
}
