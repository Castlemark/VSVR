using System.Numerics;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool GameplayHudPriorityHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_GAMEPLAY_HUD_PRIORITY_HARNESS") == "1";
    private enum HudPriorityStep { Gameplay, Pause, Settings, ResumeHidden, Resume, Inventory, Chest, Overlap, Gesture, Leave, Menu }
    private HudPriorityStep hudPriorityStep;
    private int hudPriorityFrames;
    private ClientMain? hudPriorityWorld;
    private bool hudPriorityOriginalOverlays;
    private HudOverlapDialog? hudOverlapDialog;
    private readonly HudPriorityEye?[] hudPriorityEyes = new HudPriorityEye?[2];
    private readonly TextureCaptureData?[] hudPriorityLoading = new TextureCaptureData?[2];
    private HudPriorityEye?[] hudPriorityReference = [];
    private sealed record HudPriorityEye(int Width, HotbarBounds Bounds, Dictionary<int, uint> Hud, int Preserved, int Covered,
        int DialogPixels, int OutsideHudChanges, int PreservedInFinal, int SignatureMatches);

    private void PrepareHudPriorityScenario(ClientMain world)
    {
        hudPriorityWorld = world;
        hudPriorityOriginalOverlays = world.ShouldRender2DOverlays;
        fixture = new(world);
        fixture.PrepareInventory();
        world.ShouldRender2DOverlays = true;
    }

    private void CaptureHudPriorityLoadingEye(int eye)
    {
        if (GameplayHudPriorityHarness && !workspaceStageStarted && hudPriorityLoading[eye] == null)
            hudPriorityLoading[eye] = ReadGameplayHotbarEye(eye);
    }

    private bool SampleHudPriorityWorld => GameplayHudPriorityHarness && workspaceStageStarted && !headlessDone &&
        hudPriorityStep is not (HudPriorityStep.Leave or HudPriorityStep.Menu) && hudPriorityFrames >= 5;

    private void RecordHudPriorityEye(int eye, TextureCaptureData world, TextureCaptureData hud)
    {
        var final = ReadGameplayHotbarEye(eye);
        var pixels = new Dictionary<int, uint>();
        int left = hud.Width, right = -1, top = hud.Height, bottom = -1, covered = 0, dialogPixels = 0, outside = 0;
        var original = world.Bytes!;
        var overlay = hud.Bytes!;
        var composed = final.Bytes!;
        for (int y = 0; y < hud.Height; y += 2)
        for (int x = 0; x < hud.Width; x += 2)
        {
            int p = (y * hud.Width + x) * 4;
            bool dialogChanged = PixelChanged(overlay, composed, p);
            if (dialogChanged) dialogPixels++;
            if (!PixelChanged(original, overlay, p)) continue;
            left = Math.Min(x, left);
            right = Math.Max(x, right);
            top = Math.Min(y, top);
            bottom = Math.Max(y, bottom);
            pixels.Add(p, PackRgb(overlay, p));
            if (dialogChanged && IsOverlapColor(PackRgb(composed, p))) covered++;
        }
        var reference = hudPriorityReference.ElementAtOrDefault(eye);
        int preserved = 0, inFinal = 0, matches = 0;
        if (reference != null)
        {
            foreach (var (p, value) in reference.Hud)
            {
                uint composedPixel = PackRgb(composed, p);
                if (!RgbChanged(value, composedPixel, 8)) matches++;
                if (pixels.TryGetValue(p, out uint current) && !RgbChanged(value, current, 24))
                {
                    preserved++;
                    if (!RgbChanged(value, composedPixel, 24)) inFinal++;
                }
            }
            outside = pixels.Keys.Count(p =>
            {
                int x = p / 4 % hud.Width, y = p / 4 / hud.Width;
                return x < reference.Bounds.Left - 8 || x > reference.Bounds.Right + 8 ||
                    y < reference.Bounds.Top - 8 || y > reference.Bounds.Bottom + 8;
            });
        }
        hudPriorityEyes[eye] = new(hud.Width, new(eye, left, top, right, bottom, pixels.Count),
            pixels, preserved, covered, dialogPixels, outside, inFinal, matches);
    }

    private static bool IsOverlapColor(uint color) => (color & 255) > 225 && (color >> 8 & 255) < 30 &&
        (color >> 16 & 255) > 225;

    private void ObserveHudPriorityScenario()
    {
        var world = hudPriorityWorld!;
        if (hudPriorityStep == HudPriorityStep.Menu)
        {
            if (!frontEndSubmittedThisFrame || platform.IsServerRunning ||
                ClientProgram.screenManager is not { } manager || ActiveScreen(manager) is not { ShowMainMenu: true }) return;
            for (int eye = 0; eye < 2; eye++)
            {
                Device.SelectOpenXrDefaultFramebuffer(eye);
                try { RequireHudSignatureAbsent(eye, ReadGameplayHotbarEye(eye), "front end"); }
                finally { Device.SelectOpenXrDefaultFramebuffer(0); }
            }
            RecordHudPriorityCheck("MainMenu", new { eyes = 2 });
            workspaceStage = WorkspaceScenario.Done;
            FinishDialogWorkspaceScenario(null);
            return;
        }
        if (!worldPairComposedThisFrame) return;
        if (hudPriorityStep == HudPriorityStep.Leave)
        {
            if (workspacePause == null || !MenuPanels.IsWorldDialog(workspacePause)) return;
            ClickHudPriorityPauseButton("OnLeaveWorld");
            hudPriorityStep = HudPriorityStep.Menu;
            return;
        }
        hudPriorityFrames++;
        if (hudPriorityEyes[0] == null || hudPriorityEyes[1] == null) return;
        var eyes = hudPriorityEyes.Select(eye => eye!).ToArray();
        if (hudPriorityStep == HudPriorityStep.Gameplay &&
            world.player.WorldData.CurrentGameMode is not (EnumGameMode.Survival or EnumGameMode.Guest)) return;
        if (hudPriorityStep == HudPriorityStep.Settings && workspacePause!.SingleComposer.DialogName == "escapemenu" &&
            hudPriorityFrames < 15) return;
        if (hudPriorityStep == HudPriorityStep.Chest)
        {
            workspaceChest = scenarioGui!.LoadedGuis(world)!.OfType<GuiDialogBlockEntityInventory>()
                .SingleOrDefault(dialog => dialog.IsOpened());
            if (workspaceChest == null || !MenuPanels.IsWorldDialog(workspaceChest)) return;
        }
        bool hidden = hudPriorityStep is HudPriorityStep.Pause or HudPriorityStep.Settings or HudPriorityStep.ResumeHidden;
        foreach (var sample in eyes)
        {
            if (hidden)
            {
                Require(sample.Hud.Count == 0, $"{hudPriorityStep}: eye {sample.Bounds.Eye} still drew {sample.Hud.Count} HUD samples.");
                Require(sample.SignatureMatches < hudPriorityReference[sample.Bounds.Eye]!.Hud.Count / 4,
                    $"{hudPriorityStep}: Gameplay HUD signature remains in the composed eye {sample.Bounds.Eye}.");
            }
            else
            {
                Require(sample.Hud.Count > 1000, $"{hudPriorityStep}: eye {sample.Bounds.Eye} omitted the stock hotbar.");
                if (hudPriorityStep != HudPriorityStep.Gameplay)
                {
                    var baseline = hudPriorityReference[sample.Bounds.Eye]!;
                    Require(sample.OutsideHudChanges == 0 && sample.Preserved > baseline.Hud.Count / 3 &&
                        Math.Abs(sample.Bounds.CenterX - baseline.Bounds.CenterX) < 8,
                        $"{hudPriorityStep}: eye {sample.Bounds.Eye} moved or duplicated the Gameplay HUD.");
                    Require(sample.PreservedInFinal > baseline.Hud.Count / 5,
                        $"{hudPriorityStep}: eye {sample.Bounds.Eye} did not retain the Gameplay HUD in the composed image.");
                }
            }
            if (hudPriorityStep is HudPriorityStep.Pause or HudPriorityStep.Settings or HudPriorityStep.Inventory or HudPriorityStep.Chest)
                Require(sample.DialogPixels > 1000, $"{hudPriorityStep}: stock dialog absent from eye {sample.Bounds.Eye}.");
            if (hudPriorityStep is HudPriorityStep.Overlap or HudPriorityStep.Gesture)
                Require(sample.Covered > 100, $"The foreground dialog replaced only {sample.Covered} overlapping HUD samples " +
                    $"in eye {sample.Bounds.Eye} ({sample.DialogPixels} total changed samples).");
        }

        RecordHudPriorityCheck(hudPriorityStep.ToString(), eyes.Select(sample => new
        {
            sample.Bounds, sample.Preserved, sample.PreservedInFinal, sample.Covered, sample.DialogPixels,
            sample.OutsideHudChanges, sample.SignatureMatches
        }).ToArray());
        Array.Clear(hudPriorityEyes);
        hudPriorityFrames = 0;
        switch (hudPriorityStep++)
        {
            case HudPriorityStep.Gameplay:
                hudPriorityReference = eyes;
                Require(Math.Abs(eyes[0].Bounds.CenterX - eyes[1].Bounds.CenterX) > 40,
                    "The reference HUD did not render distinctly in both eyes.");
                for (int eye = 0; eye < 2; eye++)
                    RequireHudSignatureAbsent(eye, hudPriorityLoading[eye] ??
                        throw new InvalidOperationException("No composed loading eye was captured."), "loading");
                Array.Clear(hudPriorityLoading);
                RecordHudPriorityCheck("Loading", new { eyes = 2 });
                OpenHudPriorityPause(world);
                break;
            case HudPriorityStep.Pause:
                Require(workspacePause!.SingleComposer.DialogName == "escapemenu", "The stock Pause home did not open.");
                ClickHudPriorityPauseButton("OpenSettingsMenu");
                break;
            case HudPriorityStep.Settings:
                Require(workspacePause!.SingleComposer.DialogName != "escapemenu" && workspacePause.IsOpened(),
                    "The stock Pause host did not open nested settings.");
                Require(workspacePause.OnEscapePressed() && !workspacePause.IsOpened(), "Stock settings did not close.");
                world.ShouldRender2DOverlays = false;
                break;
            case HudPriorityStep.ResumeHidden:
                world.ShouldRender2DOverlays = true;
                break;
            case HudPriorityStep.Resume:
                workspaceInventory = scenarioGui!.LoadedGuis(world)!.OfType<GuiDialogInventory>().Single();
                Require(workspaceInventory.IsOpened() || workspaceInventory.TryOpen(), "Stock Inventory did not open.");
                break;
            case HudPriorityStep.Inventory:
                RequireCaptured(workspaceInventory!);
                fixture!.Open(allowUnsupportedSpot: true);
                break;
            case HudPriorityStep.Chest:
                RequireCaptured(workspaceInventory!);
                workspaceChest!.TryClose();
                workspaceInventory!.TryClose();
                hudOverlapDialog = new(world.api);
                world.RegisterDialog(hudOverlapDialog);
                Require(hudOverlapDialog.TryOpen(), "The overlap dialog did not open.");
                break;
            case HudPriorityStep.Overlap:
                QueueHudOverlapGesture(eyes);
                break;
            case HudPriorityStep.Gesture:
                Require(hudOverlapDialog!.Clicks == 1, "The overlap gesture did not activate exactly one dialog button.");
                RecordHudPriorityCheck("Pointer", new { clicks = hudOverlapDialog.Clicks });
                RestoreHudPriorityScenario();
                fixture!.Restore();
                fixture = null;
                OpenHudPriorityPause(world);
                break;
        }
    }

    private void RecordHudPriorityCheck(string step, object detail) =>
        workspaceChecks.Add(new { scenario = $"GameplayHudPriority/{step}", status = "pass", detail });

    private void OpenHudPriorityPause(ClientMain world)
    {
        workspacePause = FindScenarioPauseMenu(world);
        Require(workspacePause.TryOpen(), "Stock Pause did not open.");
    }

    private void ClickHudPriorityPauseButton(string callback)
    {
        var action = AccessTools.FieldRefAccess<GuiElementTextButton, ActionConsumable>("onClick");
        var elements = AccessTools.FieldRefAccess<GuiComposer, Dictionary<string, GuiElement>>("interactiveElements");
        MenuPanels.QueueWorkspaceClickForHarness(elements(workspacePause!.SingleComposer).Values
            .OfType<GuiElementTextButton>().Single(item => action(item)?.Method.Name == callback));
    }

    private void RequireHudSignatureAbsent(int eye, TextureCaptureData image, string screen)
    {
        var reference = hudPriorityReference[eye]!;
        Require(image.Width == reference.Width, $"Unexpected {screen} eye {eye} extent.");
        int matches = reference.Hud.Count(pair => !RgbChanged(pair.Value, PackRgb(image.Bytes!, pair.Key), 8));
        Require(matches < reference.Hud.Count / 4,
            $"The {screen} eye {eye} retained {matches}/{reference.Hud.Count} Gameplay HUD samples.");
    }

    private void QueueHudOverlapGesture(HudPriorityEye[] eyes)
    {
        var dialog = hudOverlapDialog!;
        var panel = MenuPanels.DialogWorkspace.GeometryFor(dialog)!.Value;
        var pixel = VrMenuPanels.ControlCenter(dialog.Button);
        var point = panel.SurfacePoint(pixel.X / panel.Extent.Width, pixel.Y / panel.Extent.Height) + panel.Offset;
        for (int eye = 0; eye < 2; eye++)
        {
            var sample = eyes[eye];
            var clip = Vector4.Transform(new Vector4(point, 1),
                VulkanDevice.MenuViewProjection(Device.OpenXr!.MenuEye(eye), panel.Anchor));
            int x = (int)((clip.X / clip.W + 1) * sample.Width / 2);
            int y = (int)((clip.Y / clip.W + 1) * sample.Width / 2);
            Require(x >= sample.Bounds.Left && x <= sample.Bounds.Right && y >= sample.Bounds.Top && y <= sample.Bounds.Bottom,
                $"The test button is not aimed through the visible HUD in eye {eye}: ({x}, {y}), {sample.Bounds}.");
        }
        MenuPanels.QueueWorkspaceControlSampleForHarness(dialog, dialog.Button, 0, 1, 0);
    }

    private void RestoreHudPriorityScenario()
    {
        if (hudPriorityWorld is not { disposed: false } world) return;
        if (workspaceChest?.IsOpened() == true) workspaceChest.TryClose();
        if (workspaceInventory?.IsOpened() == true) workspaceInventory.TryClose();
        if (workspacePause?.IsOpened() == true) workspacePause.TryClose();
        if (hudOverlapDialog is { } dialog)
        {
            dialog.TryClose();
            world.UnregisterDialog(dialog);
            dialog.Dispose();
            hudOverlapDialog = null;
        }
        world.ShouldRender2DOverlays = hudPriorityOriginalOverlays;
    }

    private sealed class HudOverlapDialog(ICoreClientAPI api) : GuiDialog(api)
    {
        public override string ToggleKeyCombinationCode => null!;
        internal int Clicks { get; private set; }
        internal GuiElement Button => SingleComposer.GetElement("overlap");

        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            // A tall unpainted region keeps the panel centered while its button
            // crosses the HUD. Magenta makes the priority observable in both eyes.
            SingleComposer = capi.Gui.CreateCompo("gameplay-hud-priority-fixture", ElementBounds.Fixed(245, 180, 240, 680))
                .AddStaticCustomDraw(ElementBounds.Fixed(0, 560, 240, 90), (context, _, bounds) =>
                {
                    context.SetSourceRGB(1, 0, 1);
                    context.Rectangle(bounds.bgDrawX, bounds.bgDrawY, bounds.InnerWidth, bounds.InnerHeight);
                    context.Fill();
                })
                .AddSmallButton("Overlap", () => { Clicks++; return true; }, ElementBounds.Fixed(74, 613, 92, 35),
                    key: "overlap")
                .Compose();
        }
    }
}
