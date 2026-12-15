using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool ReticleHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_GAMEPLAY_CROSSHAIR_HARNESS") == "1";
    private static bool GameplayCrosshairHarness => AimPromptsHarness || ReticleHarness;
    private enum CrosshairStep
    {
        NearBlock, OffsetBlock, FarBlock, NearEntity, HelpBehind, HelpCenter, HeadTurn, TooNear, Offscreen,
        PartialClip, Miss, Dialog, Hidden, MirrorTargetInfo, Pause, Settings, Leave, FrontEnd
    }
    private CrosshairStep crosshairStep;
    private ClientMain? crosshairWorld;
    private CrosshairFixture? crosshairFixture, crosshairRestore;
    private CrosshairTakeover? crosshairTakeover;
    private bool crosshairOriginalOverlays;
    [ThreadStatic] internal static bool CrosshairFixtureMouseGrabbed;
    private int crosshairFrames;
    private readonly TextureCaptureData?[] crosshairEyes = new TextureCaptureData?[2], crosshairLoading = new TextureCaptureData?[2];
    private readonly Vector2[] crosshairMissPositions = new Vector2[2];
    private EntitySelection? crosshairSavedEntity;
    private BlockSelection? crosshairSavedBlock;
    private bool crosshairSelectionSaved;
    private bool crosshairDialogRetainedGrab;
    private Vector3 crosshairMissReference;

    private void PrepareCrosshairScenario(ClientMain world)
    {
        crosshairWorld = world;
        crosshairOriginalOverlays = world.ShouldRender2DOverlays;
        world.ShouldRender2DOverlays = true;
        if (AimPromptsHarness) PrepareAimPromptFixture(world);
        crosshairFixture = new(AimPromptsHarness ? .999 : 1.019, SetCrosshairFixture);
        crosshairRestore = new(1.021, RestoreCrosshairSelection);
        world.api.Event.RegisterRenderer(crosshairFixture, EnumRenderStage.Ortho, "crosshair-fixture");
        world.api.Event.RegisterRenderer(crosshairRestore, EnumRenderStage.Ortho, "crosshair-fixture-restore");
    }

    // Seed the stock client-facing selection only around its reticle draw. No
    // fixture blocks/entities, server interactions or persistent settings.
    private void SetCrosshairFixture()
    {
        if (OpenXrEye < 0 || !eyeCameraApplied || crosshairWorld is not { } world) return;
        // A hidden SDL window cannot capture a physical mouse. Supply the
        // same stock grab state before and during dialog takeover at draw time.
        CrosshairFixtureMouseGrabbed = crosshairStep != CrosshairStep.MirrorTargetInfo;
        if (crosshairStep == CrosshairStep.Dialog)
            crosshairDialogRetainedGrab = world.MouseGrabbed;
        crosshairSavedBlock = world.BlockSelection;
        crosshairSavedEntity = world.EntitySelection;
        crosshairSelectionSaved = true;
        world.BlockSelection = null;
        world.EntitySelection = null;
        var right = Vector2.Normalize(new((float)centreCamera[0], (float)centreCamera[8]));
        if (crosshairStep == CrosshairStep.Miss)
        {
            if (OpenXrEye == 0)
            {
                var player = world.EntityPlayer;
                var p = player.Pos;
                const double missDistance = 16;
                double dx = p.X + player.LocalEyePos.X - centreEyeX - missDistance * Math.Cos(p.Pitch) * Math.Sin(p.Yaw);
                double dy = p.Y + player.LocalEyePos.Y - centreEyeY + missDistance * Math.Sin(p.Pitch);
                double dz = p.Z + player.LocalEyePos.Z - centreEyeZ - missDistance * Math.Cos(p.Pitch) * Math.Cos(p.Yaw);
                crosshairMissReference = new((float)(dx * right.X + dz * right.Y), (float)dy,
                    (float)(dx * right.Y - dz * right.X));
            }
            if (AimPromptsHarness) TickAimPromptFixture();
            return;
        }

        var (lateral, vertical, distance) = CrosshairTarget();
        var hit = new Vec3d(centreEyeX + right.X * lateral + right.Y * distance, centreEyeY + vertical,
            centreEyeZ + right.Y * lateral - right.X * distance);
        if (AimPromptsHarness)
            SetAimPromptTarget(world, hit);
        else if (IsNearCrosshairEntity)
        {
            var entity = world.EntityPlayer;
            world.EntitySelection = new()
            {
                Entity = entity, Position = entity.Pos.XYZ,
                HitPosition = hit.SubCopy(entity.Pos.X, entity.Pos.Y, entity.Pos.Z)
            };
        }
        else
        {
            var block = hit.AsBlockPos;
            world.BlockSelection = CrosshairBlockSelection(block, hit);
        }
    }

    private BlockSelection CrosshairBlockSelection(BlockPos hitCell, Vec3d hit)
    {
        bool offset = crosshairStep == CrosshairStep.OffsetBlock;
        var cell = hitCell.Copy();
        if (offset) cell.Add(BlockFacing.UP);
        return new()
        {
            Position = cell, Face = BlockFacing.UP, DidOffset = offset,
            HitPosition = hit.SubCopy(hitCell.X, hitCell.InternalY, hitCell.Z)
        };
    }

    private void RestoreCrosshairSelection()
    {
        CrosshairFixtureMouseGrabbed = false;
        if (!crosshairSelectionSaved || crosshairWorld is not { } world) return;
        world.BlockSelection = crosshairSavedBlock;
        world.EntitySelection = crosshairSavedEntity;
        crosshairSelectionSaved = false;
    }

    private bool IsNearCrosshairEntity => crosshairStep is CrosshairStep.NearEntity or CrosshairStep.HelpBehind or CrosshairStep.HelpCenter;

    private (float Lateral, float Vertical, float Distance) CrosshairTarget(CrosshairStep? step = null) => (step ?? crosshairStep) switch
    {
        CrosshairStep.HeadTurn when AimPromptsHarness => (-.10f, .045f, .45f),
        CrosshairStep.NearBlock or CrosshairStep.OffsetBlock => (.065f, .045f, .3f),
        CrosshairStep.NearEntity or CrosshairStep.HelpBehind or CrosshairStep.HelpCenter => (-.065f, .045f, .3f),
        // Inside both optical frusta, but in front of the stock 0.1 m near
        // plane. A 1 mm point is off-screen from either eye even without depth clipping.
        CrosshairStep.TooNear => (0, 0, .06f),
        // Just beyond the left eye's right edge, inside the wider right eye.
        CrosshairStep.PartialClip => (2.971f, .12f, 3f),
        _ => (.16f, .12f, 3f)
    };

    private float CrosshairHeadYaw => crosshairStep switch
    {
        CrosshairStep.Offscreen => 1.35f,
        CrosshairStep.HeadTurn or CrosshairStep.Dialog or CrosshairStep.Hidden => .4f,
        _ => 0
    };

    private bool SampleCrosshairWorld => GameplayCrosshairHarness && crosshairWorld != null &&
        !headlessDone && (crosshairFrames >= 5 || crosshairStep is CrosshairStep.Pause or CrosshairStep.Settings);

    private void BackCrosshairScenarioEye()
    {
        // Isolate the reticle from the world, hotbar and survival art. The
        // capture still sees the final composed eye, including foreground dialogs.
        if (SampleCrosshairWorld)
            Device.ClearNativeColor(PassDeclaration.DefaultFramebuffer, 0, .035f, .035f, .035f, 1);
    }

    private void CaptureCrosshairScenarioEye(int eye)
    {
        if (SampleCrosshairWorld) crosshairEyes[eye] = ReadGameplayHotbarEye(eye);
    }

    private void CaptureCrosshairFrontEndEye(int eye)
    {
        if (headlessDone) return;
        if (!workspaceStageStarted) crosshairLoading[eye] ??= ReadGameplayHotbarEye(eye);
        if (crosshairStep == CrosshairStep.FrontEnd && crosshairWorld == null)
            crosshairEyes[eye] = ReadGameplayHotbarEye(eye);
    }

    private void ObserveCrosshairScenario()
    {
        if (crosshairStep == CrosshairStep.Leave)
        {
            if (!worldPairComposedThisFrame || workspacePause == null || !MenuPanels.IsWorldDialog(workspacePause)) return;
            ClickHudPriorityPauseButton("OnLeaveWorld");
            crosshairStep = CrosshairStep.FrontEnd;
            return;
        }
        if (crosshairStep == CrosshairStep.FrontEnd)
        {
            if (!frontEndSubmittedThisFrame || platform.IsServerRunning ||
                ClientProgram.screenManager is not { } manager || ActiveScreen(manager) is not { ShowMainMenu: true } ||
                crosshairEyes.Any(image => image == null)) return;
            CheckCrosshairAbsent(crosshairEyes, "front end");
            workspaceStage = WorkspaceScenario.Done;
            FinishDialogWorkspaceScenario(null);
            return;
        }
        if (!worldPairComposedThisFrame) return;
        crosshairFrames++;
        if (crosshairEyes.Any(image => image == null)) return;
        if (crosshairStep == CrosshairStep.Settings && workspacePause!.SingleComposer.DialogName == "escapemenu") return;
        var locations = new Vector2[2];
        object? edge = null;
        for (int eye = 0; eye < 2; eye++)
        {
            var image = crosshairEyes[eye]!;
            var (x, y, depth) = ExpectedCrosshair(eye, image);
            switch (crosshairStep)
            {
                case CrosshairStep.Miss:
                    // Expect a single centered-on-aim cross, not two copies at
                    // image center: the simulated eye frusta are asymmetric.
                    locations[eye] = FindCrosshair(image, x, y, 3, hostile: false);
                    crosshairMissPositions[eye] = locations[eye];
                    break;
                case CrosshairStep.TooNear or CrosshairStep.Offscreen:
                    var ink = FirstCrosshairInk(image);
                    Require(ink == null, $"{crosshairStep}: eye {eye} retained bright pixels on the reticle backdrop at {ink}.");
                    break;
                case CrosshairStep.PartialClip when eye == 0:
                    edge = CheckClippedCrosshair(image, x, y);
                    break;
                case CrosshairStep.Dialog or CrosshairStep.Hidden or CrosshairStep.MirrorTargetInfo or CrosshairStep.Pause or CrosshairStep.Settings:
                    Require(!HasEitherCrosshair(image, x, y), $"{crosshairStep}: eye {eye} still has a reticle.");
                    break;
                default:
                    locations[eye] = FindCrosshair(image, x, y, 5, IsNearCrosshairEntity ||
                        (AimPromptsHarness && crosshairStep is CrosshairStep.FarBlock or CrosshairStep.HeadTurn));
                    Require(depth > 0, "The fixture target should be in front of both eyes.");
                    break;
            }
        }
        if (IsNearCrosshairEntity ||
            crosshairStep is CrosshairStep.NearBlock or CrosshairStep.OffsetBlock or CrosshairStep.FarBlock or CrosshairStep.HeadTurn or CrosshairStep.Miss)
            Require(Math.Abs(locations[0].X - locations[1].X) >
                (AimPromptsHarness && crosshairStep is CrosshairStep.NearBlock or CrosshairStep.OffsetBlock ? 15 : 40),
                $"{crosshairStep}: the final eyes duplicated the reticle.");
        workspaceChecks.Add(new { scenario = $"GameplayCrosshair/{crosshairStep}", status = "pass",
            locations = locations.Select(p => new { p.X, p.Y }), edge });
        if (AimPromptsHarness) CheckAimPromptImages();
        Array.Clear(crosshairEyes);
        crosshairFrames = 0;
        var world = crosshairWorld!;
        switch (crosshairStep++)
        {
            case CrosshairStep.Offscreen when AimPromptsHarness:
                crosshairStep = CrosshairStep.Miss;
                break;
            case CrosshairStep.Miss:
                CheckCrosshairAbsent(crosshairLoading, "loading");
                Array.Clear(crosshairLoading);
                crosshairTakeover = new(world.api);
                world.RegisterDialog(crosshairTakeover);
                Require(crosshairTakeover.TryOpen(), "Dialog fixture did not take over.");
                break;
            case CrosshairStep.Dialog:
                Require(crosshairDialogRetainedGrab && MenuPanels.IsWorldDialog(crosshairTakeover!),
                    "No captured dialog with gameplay mouse capture.");
                crosshairTakeover!.TryClose();
                world.ShouldRender2DOverlays = false;
                break;
            case CrosshairStep.Hidden:
                world.ShouldRender2DOverlays = true;
                if (AimPromptsHarness) break;
                crosshairStep = CrosshairStep.Pause;
                OpenHudPriorityPause(world);
                break;
            case CrosshairStep.MirrorTargetInfo:
                OpenHudPriorityPause(world);
                break;
            case CrosshairStep.Pause:
                ClickHudPriorityPauseButton("OpenSettingsMenu");
                break;
            case CrosshairStep.Settings:
                Require(workspacePause!.OnEscapePressed() && !workspacePause.IsOpened(), "Stock settings did not close.");
                RestoreCrosshairScenario();
                OpenHudPriorityPause(world);
                break;
        }
        if (AimPromptsHarness && crosshairWorld != null) SetAimPromptVisibility();
        SetRowHeadYaw(CrosshairHeadYaw);
    }

    // Independent optical oracle: project known fixture offsets through the
    // simulated lens tangents and 64 mm IPD (not the game camera/projection matrices).
    private (int X, int Y, float Depth) ExpectedCrosshair(int eye, TextureCaptureData image, CrosshairStep? step = null)
    {
        if (AimPromptsHarness && step == null && crosshairStep is CrosshairStep.NearBlock or CrosshairStep.OffsetBlock)
        {
            var hit = ProjectHudScenarioPoint(eye, aimBlockHit);
            return ((int)(hit.X * image.Width), (int)(hit.Y * image.Height), -aimBlockHit.Z);
        }
        var (x, y, depth) = (step ?? crosshairStep) == CrosshairStep.Miss
            ? (crosshairMissReference.X, crosshairMissReference.Y, crosshairMissReference.Z) : CrosshairTarget(step);
        if (MinimapDepthProbe)
        {
            var point = ProjectHudScenarioPoint(eye, new(x, y, -depth));
            return ((int)(point.X * image.Width), (int)(point.Y * image.Height), depth);
        }
        float yaw = step == null ? CrosshairHeadYaw : step == CrosshairStep.HeadTurn ? .4f : 0f;
        float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
        float horizontal = c * x + s * depth + (eye == 0 ? .032f : -.032f);
        float forward = c * depth - s * x;
        var view = Device.OpenXr!.Eye(eye);
        float l = MathF.Tan(view.AngleLeft), r = MathF.Tan(view.AngleRight);
        float b = MathF.Tan(view.AngleDown), t = MathF.Tan(view.AngleUp);
        return ((int)((horizontal / forward - l) / (r - l) * image.Width),
            (int)((y / forward - b) / (t - b) * image.Height), forward);
    }

    private static Vector2 FindCrosshair(TextureCaptureData image, int x, int y, int radius, bool hostile)
    {
        for (int dy = -radius; dy <= radius; dy++)
        for (int dx = -radius; dx <= radius; dx++)
            if (CrosshairShape(image, x + dx, y + dy, hostile)) return new(x + dx, y + dy);
        throw new InvalidOperationException($"Missing {(hostile ? "entity" : "neutral")} reticle near ({x}, {y}).");
    }

    private static object CheckClippedCrosshair(TextureCaptureData image, int centerX, int centerY)
    {
        int outside = centerX - (image.Width - 1);
        Require(outside is >= 2 and <= 5, "Partial clip fixture must put the left-eye center just beyond the right edge.");
        int edgePixels = 0;
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
        {
            if (!CrosshairInk(image, x, y, hostile: false)) continue;
            Require(x >= image.Width - 12 && Math.Abs(y - centerY) <= 4,
                $"PartialClip: unexpected left-eye reticle ink at ({x}, {y}).");
            if (x == image.Width - 1) edgePixels++;
        }
        Require(edgePixels > 0, "PartialClip: the left-eye reticle arm did not survive at the viewport edge.");
        return new { outside, edgePixels };
    }

    private static bool HasCrosshair(TextureCaptureData image, int x, int y, int radius, bool hostile)
    {
        for (int dy = -radius; dy <= radius; dy++)
        for (int dx = -radius; dx <= radius; dx++)
            if (CrosshairShape(image, x + dx, y + dy, hostile)) return true;
        return false;
    }

    private static bool CrosshairShape(TextureCaptureData image, int x, int y, bool hostile) =>
        CrosshairInk(image, x, y, hostile) && CrosshairInk(image, x - 6, y, hostile) &&
        CrosshairInk(image, x + 6, y, hostile) && CrosshairInk(image, x, y - 6, hostile) &&
        CrosshairInk(image, x, y + 6, hostile) && !CrosshairInk(image, x + 5, y + 5, hostile) &&
        !CrosshairInk(image, x - 5, y - 5, hostile);

    private static bool CrosshairInk(TextureCaptureData image, int x, int y, bool hostile)
    {
        if ((uint)x >= image.Width || (uint)y >= image.Height) return false;
        uint pixel = PackRgb(image.Bytes!, (y * image.Width + x) * 4);
        uint red = pixel & 255, green = pixel >> 8 & 255, blue = pixel >> 16 & 255;
        return hostile ? red > 100 && red > green + 35 && red > blue + 35 : red > 170 && green > 170 && blue > 170;
    }

    private static (int X, int Y)? FirstCrosshairInk(TextureCaptureData image)
    {
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
            if (CrosshairInk(image, x, y, hostile: false) || CrosshairInk(image, x, y, hostile: true)) return (x, y);
        return null;
    }

    private void CheckCrosshairAbsent(TextureCaptureData?[] eyes, string where)
    {
        for (int eye = 0; eye < 2; eye++)
        {
            var image = eyes[eye] ?? throw new InvalidOperationException($"Missing composed {where} eye {eye}.");
            var p = crosshairMissPositions[eye];
            Require(!HasEitherCrosshair(image, (int)p.X, (int)p.Y) &&
                !HasEitherCrosshair(image, image.Width / 2, image.Height / 2),
                $"Gameplay reticle leaked into {where}, eye {eye}.");
        }

        workspaceChecks.Add(new { scenario = $"GameplayCrosshair/{where}", status = "pass" });
        if (AimPromptsHarness) CheckAimPromptTransition(eyes, where);
    }

    private static bool HasEitherCrosshair(TextureCaptureData image, int x, int y) =>
        HasCrosshair(image, x, y, 4, hostile: false) || HasCrosshair(image, x, y, 4, hostile: true);

    private void RestoreCrosshairScenario()
    {
        RestoreCrosshairSelection();
        if (crosshairWorld is not { } world) return;
        crosshairWorld = null;
        SetRowHeadYaw(0);
        if (AimPromptsHarness) RestoreAimPromptFixture();
        if (world.disposed) return;
        world.api.Event.UnregisterRenderer(crosshairFixture!, EnumRenderStage.Ortho);
        world.api.Event.UnregisterRenderer(crosshairRestore!, EnumRenderStage.Ortho);
        if (workspacePause?.IsOpened() == true) workspacePause.TryClose();
        if (crosshairTakeover is { } dialog)
        {
            dialog.TryClose();
            world.UnregisterDialog(dialog);
            dialog.Dispose();
        }
        world.ShouldRender2DOverlays = crosshairOriginalOverlays;
    }

    private sealed class CrosshairFixture(double order, Action render) : IRenderer
    {
        public double RenderOrder => order;
        public int RenderRange => int.MaxValue;
        public void OnRenderFrame(float deltaTime, EnumRenderStage stage) => render();
        public void Dispose() { }
    }

    private sealed class CrosshairTakeover(ICoreClientAPI api) : GuiDialog(api)
    {
        public override string ToggleKeyCombinationCode => null!;
        public override bool PrefersUngrabbedMouse => false;
        public override void OnGuiOpened()
        {
            SingleComposer = capi.Gui.CreateCompo("crosshair-takeover-fixture", ElementBounds.Fixed(245, 180, 240, 90))
                .AddSmallButton("Dialog input", () => true, ElementBounds.Fixed(40, 25, 160, 35))
                .Compose();
        }
    }
}
