using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool GameplayHotbarHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_GAMEPLAY_HOTBAR_HARNESS") == "1";
    private readonly HotbarEyePixels?[] hotbarEyes = new HotbarEyePixels?[2];
    private readonly List<object> hotbarChecks = [];
    private enum HotbarStep
    {
        Empty, Icon, Count, Selection, HeadTurn, CharacterTurn, BeforeWall, NearWall, FixedLayout, NoBacking, Farther,
        GazeAway, FadeIn, GazeHeld, LookAwayDelay, FadeOut, Hidden, QuickReturn, ReturnSettled, HiddenAgain, HeadFallback,
        Recenter, SlowHold, SlowFade, SlowHidden
    }
    private HotbarStep hotbarStep;
    private bool TestingHudGaze => GameplayHotbarHarness && hotbarStep >= HotbarStep.GazeAway;
    private int hotbarFrames;
    private ClientMain? hotbarWorld;
    private ItemSlot? fixtureSlot;
    private ItemStack? originalStack;
    private float unsetHudDistanceCm;
    private int originalHotbarSelection;
    private float originalHotbarYaw;
    private readonly List<BlockPos> hotbarWall = [];
    private HotbarEyePixels?[] previousHotbarEyes = [];
    private HotbarEyePixels?[] turnedHeadEyes = [];

    private void PrepareGameplayHotbarScenario(ClientMain world)
    {
        // Exercise the same settings reader as a profile without the persisted
        // HUD distance key, but do not modify the user's profile.
        unsetHudDistanceCm = RendererSettingsStore.Read("{}").VrHudDistanceCm;
        hotbarWorld = world;
        var manager = world.player.InventoryManager;
        originalHotbarSelection = manager.ActiveHotbarSlotNumber;
        originalHotbarYaw = world.mouseYaw;
        fixtureSlot = manager.GetHotbarInventory()?[0]
            ?? throw new InvalidOperationException("The first stock hotbar slot is unavailable.");
        originalStack = fixtureSlot.Itemstack;
        SetFixtureStack(null);
        manager.ActiveHotbarSlotNumber = 1;
    }

    private void SetFixtureStack(ItemStack? stack)
    {
        // Client fixture only; let the stock inventory's slot notification update
        // its icons and quantities. No packet is sent to change the server stack.
        fixtureSlot!.Itemstack = stack;
        fixtureSlot.MarkDirty();
    }

    private void RestoreGameplayHotbarScenario()
    {
        if (hotbarWorld is not { } world) return;
        hotbarWorld = null;
        ((SimulatedXrRuntime)Device.OpenXr!).SimulatedGazeDirection = null;
        ((SimulatedXrRuntime)Device.OpenXr!).SimulatedFrameInterval = null;
        if (hudRecentered) ((SimulatedXrRuntime)Device.OpenXr!).RecenterLocalYaw(-HudRecenterYaw);
        SetRowHeadYaw(0);
        world.mouseYaw = originalHotbarYaw;
        world.player.InventoryManager.ActiveHotbarSlotNumber = originalHotbarSelection;
        if (fixtureSlot != null) SetFixtureStack(originalStack);
        foreach (var block in hotbarWall)
        {
            world.BlockAccessor.SetBlock(0, block);
            world.BlockAccessor.MarkBlockDirty(block);
        }
        hotbarWall.Clear();
    }

    private TextureCaptureData? CaptureGameplayHotbarEye(int eye)
    {
        // Gaze timing uses 20 ms per frame in the scenario.
        int framesBeforeCapture = TestingHudGaze ? hotbarStep switch
        {
            HotbarStep.FadeIn => 1,
            HotbarStep.GazeHeld => 2,
            HotbarStep.LookAwayDelay => 99,
            HotbarStep.FadeOut => 4,
            HotbarStep.QuickReturn => 0,
            HotbarStep.ReturnSettled => 4,
            HotbarStep.HiddenAgain => 110,
            HotbarStep.Recenter => 115,
            HotbarStep.SlowHold => 9,
            HotbarStep.SlowFade or HotbarStep.SlowHidden => 0,
            _ => 18
        } : SettleFrames;
        if (!(GameplayHotbarHarness || GameplayHotbarItemDepthHarness) ||
            !workspaceStageStarted || headlessDone || hotbarFrames < framesBeforeCapture) return null;
        // The item fixture tests decoration pixels over a known constant
        // backdrop, so time-varying scene color cannot pass those assertions.
        if (GameplayHotbarItemDepthHarness || TestingHudGaze || (GameplayHotbarHarness &&
            hotbarStep is HotbarStep.FixedLayout or HotbarStep.NoBacking))
            Device.ClearNativeColor(PassDeclaration.DefaultFramebuffer, 0, .04f, .04f, .04f, 1);
        return ReadGameplayHotbarEye(eye);
    }

    private TextureCaptureData ReadGameplayHotbarEye(int eye) =>
        Device.ReadTextureForParity(Device.DefaultColorTextureId)
        ?? throw new InvalidOperationException("Could not read the final Gameplay HUD eye.");

    private const int SettleFrames = 5;

    private void OccludeGameplayHotbarForHarness()
    {
        if (GameplayHotbarHarness && !headlessDone && hotbarStep == HotbarStep.NearWall)
            // Stock UI may already have cleared world depth. Put nearer depth
            // back to make the world/HUD depth isolation test sensitive to that.
            Device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, .01f);
    }

    private void RecordGameplayHotbarEye(int eye, TextureCaptureData before)
    {
        var after = ReadGameplayHotbarEye(eye);
        int left = after.Width, right = -1, top = after.Height, bottom = -1, pixels = 0;
        var artwork = new Dictionary<int, uint>();
        var source = before.Bytes!;
        var final = after.Bytes!;
        int xStep = GameplayHotbarItemDepthHarness ? 1 : 2;
        for (int y = 0; y < after.Height; y += 2)
        for (int x = 0; x < after.Width; x += xStep)
        {
            int p = (y * after.Width + x) * 4;
            if (!PixelChanged(source, final, p)) continue;
            left = Math.Min(x, left);
            right = Math.Max(x, right);
            top = Math.Min(y, top);
            bottom = Math.Max(y, bottom);
            pixels++;
            artwork.Add(y * after.Width + x, PackRgb(final, p));
        }
        var bounds = new HotbarBounds(eye, left, top, right, bottom, pixels);
        var backing = new List<uint>(21);
        if (pixels > 0)
            for (int dy = -10; dy <= 10; dy += 10)
            for (int dx = -90; dx <= 90; dx += 30)
                backing.Add(PackRgb(source, ((bounds.CenterY + dy) * after.Width + bounds.CenterX + dx) * 4));
        hotbarEyes[eye] = new(bounds, artwork, backing);
    }

    private object? ObserveGameplayHotbarScenario()
    {
        hotbarFrames++;
        if (hotbarEyes[0] is not { } left || hotbarEyes[1] is not { } right) return null;
        if (TestingHudGaze) return ObserveGameplayHudGaze(left, right);
        Require(left.Bounds.Pixels > 1000 && right.Bounds.Pixels > 1000, "Stock hotbar absent from the final stereo eyes.");
        Require(Math.Abs(left.Bounds.CenterX - right.Bounds.CenterX) > 40,
            "The two final eyes do not have distinct hotbar projections.");
        if (hotbarStep is HotbarStep.Empty or HotbarStep.HeadTurn or HotbarStep.Farther)
        {
            var (panel, placement, _) = MenuPanels.GameplayHudFaceForHarness();
            var center = Vector3.Transform(panel.ControlPoint(.5f, .5f, VrControlDepth.Flat), placement);
            var normal = Vector3.TransformNormal(Vector3.UnitZ, placement);
            Require(Vector3.Dot(normal, Vector3.Normalize(-center)) > .9999f,
                "The hotbar face does not point toward the neutral eye midpoint.");
            if (hotbarStep == HotbarStep.Farther)
            {
                var edge = panel.SurfacePoint(1, .5f) - panel.SurfacePoint(.5f, .5f);
                Require(Math.Abs(center.Z + .80f + MenuPanels.DepthSettings.VrPanelRecessCm * .01f) < .001f &&
                    Math.Abs(center.Y + .6491f) < .002f &&
                    Math.Abs(edge.X - .3888f) < .002f && Math.Abs(edge.Z - .1932f) < .002f,
                    $"Unexpected fixed HUD center or curvature: {center}, {edge}.");
            }
        }
        var world = hotbarWorld!;
        var current = hotbarEyes.ToArray();
        var details = new List<int>();
        for (int eye = 0; eye < current.Length; eye++)
        {
            var sample = current[eye]!;
            var bounds = sample.Bounds;
            var previous = previousHotbarEyes.ElementAtOrDefault(eye);
            switch (hotbarStep)
            {
                case HotbarStep.Icon:
                case HotbarStep.Count:
                case HotbarStep.Selection:
                    Require(Math.Abs(bounds.CenterX - previous!.Bounds.CenterX) < 8,
                        "Changing stock hotbar state moved the HUD.");
                    // The first numbered slot starts 110 pixels into the stock
                    // 850 px row. Count is toward its right side; selection
                    // updates the outlines of the first and second slots.
                    float start = hotbarStep == HotbarStep.Count ? .16f : .127f;
                    float end = hotbarStep == HotbarStep.Selection ? .24f : .19f;
                    int changed = ChangedArtwork(sample, previous, start, end);
                    Require(changed >= (hotbarStep == HotbarStep.Count ? 8 : 30),
                        $"Stock {hotbarStep} did not change the expected hotbar pixels in eye {eye}.");
                    details.Add(changed);
                    break;
                case HotbarStep.HeadTurn:
                    Require(Math.Abs(bounds.CenterX - previous!.Bounds.CenterX) > 175,
                        "The HUD followed a head-only turn instead of staying with the body.");
                    break;
                case HotbarStep.CharacterTurn:
                    var headTurn = turnedHeadEyes[eye]!;
                    Require(Math.Abs(bounds.CenterX - headTurn.Bounds.CenterX) < 12,
                        "The HUD did not follow the character turn at fixed headset yaw.");
                    Require(ChangedBackdrop(sample, headTurn) >= 5,
                        "The world did not visibly turn with the character.");
                    break;
                case HotbarStep.NearWall:
                    int changedBackdrop = ChangedBackdrop(sample, previous!);
                    Require(Math.Abs(bounds.CenterX - previous!.Bounds.CenterX) < 12 &&
                        bounds.Pixels > previous.Bounds.Pixels / 2,
                        $"Nearby depth obscured or moved the hotbar in eye {eye}: {previous.Bounds} → {bounds}.");
                    Require(changedBackdrop >= 5,
                        $"Wall did not change the backdrop in eye {eye} ({changedBackdrop}/21 samples).");
                    details.Add(changedBackdrop);
                    break;
                case HotbarStep.NoBacking:
                    // Same pose and artwork, with the backing disabled. The two
                    // ends should each lose pixels, while the row remains visible.
                    int leftWall = ChangedArtwork(previous!, sample, 0, .12f, threshold: 8);
                    int rightWall = ChangedArtwork(previous!, sample, .88f, 1, threshold: 8);
                    Require(leftWall > 20 && rightWall > 20,
                        $"Expected thickness to affect both hotbar ends in eye {eye}: {leftWall}/{rightWall} pixels.");
                    details.AddRange([leftWall, rightWall]);
                    break;
            }
        }
        var defaultLayout = hotbarStep == HotbarStep.FixedLayout ? CheckDefaultHudDistance(left, right) : null;
        var evidence = new { step = hotbarStep.ToString(), left = left.Bounds, right = right.Bounds, changed = details,
            defaultLayout };
        hotbarChecks.Add(evidence);
        workspaceChecks.Add(new { scenario = $"GameplayHotbar/{hotbarStep}", status = "pass", detail = evidence });
        previousHotbarEyes = current;
        Array.Clear(hotbarEyes);
        hotbarFrames = 0;
        switch (hotbarStep++)
        {
            case HotbarStep.Empty:
                SetFixtureStack(new ItemStack(world.GetItem(new AssetLocation("game:flint")), 1));
                break;
            case HotbarStep.Icon:
                SetFixtureStack(new ItemStack(fixtureSlot!.Itemstack!.Collectible, 27));
                break;
            case HotbarStep.Count:
                world.player.InventoryManager.ActiveHotbarSlotNumber = 0;
                break;
            case HotbarStep.Selection:
                SetRowHeadYaw(.28f);
                break;
            case HotbarStep.HeadTurn:
                turnedHeadEyes = current;
                world.mouseYaw += .7f;
                break;
            case HotbarStep.CharacterTurn:
                SetRowHeadYaw(0);
                world.mouseYaw = WallYaw(world);
                break;
            case HotbarStep.BeforeWall:
                PlaceHotbarWall(world);
                break;
            case HotbarStep.NearWall:
                ((SimulatedXrRuntime)Device.OpenXr!).SetHeadPose(default, 0, -MathF.PI * 59 / 180);
                break;
            case HotbarStep.Farther:
                var xr = (SimulatedXrRuntime)Device.OpenXr!;
                xr.SimulatedFrameInterval = .02f;
                xr.SetHeadPose(default, 0, HudDefaultGazePitch);
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
        }
        return null;
    }

    private object? ObserveGameplayHudGaze(HotbarEyePixels left, HotbarEyePixels right)
    {
        var xr = (SimulatedXrRuntime)Device.OpenXr!;
        int[] visible = [left.Bounds.Pixels, right.Bounds.Pixels];
        Require(hotbarStep is HotbarStep.GazeAway or HotbarStep.Hidden or HotbarStep.HiddenAgain or HotbarStep.SlowHidden
            ? visible.All(pixels => pixels == 0)
            : visible.All(pixels => pixels > 1000), $"Unexpected HUD visibility at {hotbarStep}: {visible[0]}/{visible[1]}.");
        long[] contrast = [MeasureContrast(left), MeasureContrast(right)];
        var defaultLayout = hotbarStep == HotbarStep.HeadFallback ? CheckDefaultHudDistance(left, right) : null;
        var detail = new { stage = hotbarStep.ToString(), visible, contrast, defaultLayout };
        workspaceChecks.Add(new { scenario = $"GameplayHotbar/{hotbarStep}", status = "pass", detail });
        hotbarChecks.Add(detail);
        Array.Clear(hotbarEyes);
        hotbarFrames = 0;
        switch (hotbarStep++)
        {
            case HotbarStep.GazeAway:
                // Look at the HUD with the eyes while the headset is pitched above it.
                xr.SetHeadPose(default, 0, -MathF.PI * 40 / 180);
                xr.SimulatedGazeDirection = hudTargetGaze;
                break;
            case HotbarStep.FadeIn:
                hudFadeInContrast = contrast;
                break;
            case HotbarStep.GazeHeld:
                for (int eye = 0; eye < 2; eye++)
                    Require(contrast[eye] > hudFadeInContrast[eye] * 1.5, "HUD did not brighten gradually in both eyes.");
                hudFullContrast = contrast;
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case HotbarStep.LookAwayDelay:
                for (int eye = 0; eye < 2; eye++)
                    Require(Math.Abs(contrast[eye] - hudFullContrast[eye]) < hudFullContrast[eye] * .02,
                        "HUD brightness changed before the two-second look-away delay elapsed.");
                break;
            case HotbarStep.FadeOut:
                for (int eye = 0; eye < 2; eye++)
                    Require(contrast[eye] < hudFullContrast[eye] * .85, "HUD did not fade out gradually in both eyes.");
                break;
            case HotbarStep.Hidden:
                xr.SimulatedGazeDirection = hudTargetGaze;
                break;
            case HotbarStep.QuickReturn:
                xr.SimulatedGazeDirection = -Vector3.UnitZ;
                break;
            case HotbarStep.ReturnSettled:
                for (int eye = 0; eye < 2; eye++)
                    Require(Math.Abs(contrast[eye] - hudFullContrast[eye]) < hudFullContrast[eye] * .02,
                        "A brief gaze hit after hiding left the HUD stuck at partial opacity.");
                break;
            case HotbarStep.HiddenAgain:
                xr.SetHeadPose(default, 0, HudDefaultGazePitch);
                xr.SimulatedGazeDirection = null;
                break;
            case HotbarStep.HeadFallback:
                hudBeforeRecenter = [left.Bounds, right.Bounds];
                xr.RecenterLocalYaw(HudRecenterYaw);
                hudRecentered = true;
                break;
            case HotbarStep.Recenter:
                foreach (var after in new[] { left.Bounds, right.Bounds })
                {
                    var before = hudBeforeRecenter[after.Eye];
                    Require(Math.Abs(after.CenterX - before.CenterX) <= 4 && Math.Abs(after.CenterY - before.CenterY) <= 4,
                        $"A LOCAL-space recenter moved the HUD in eye {after.Eye}: {before} -> {after}.");
                }
                hudFullContrast = contrast;
                xr.SimulatedGazeDirection = Vector3.UnitZ;
                xr.SimulatedFrameInterval = .21f;
                break;
            case HotbarStep.SlowHold:
                // Nine intervals after the first miss: still fully visible at 1.89 seconds.
                for (int eye = 0; eye < 2; eye++)
                    Require(Math.Abs(contrast[eye] - hudFullContrast[eye]) < hudFullContrast[eye] * .02,
                        "A slow frame shortened the two-second HUD hold.");
                break;
            case HotbarStep.SlowFade:
                // At 2.10 seconds, the 150 ms fade should be in progress.
                for (int eye = 0; eye < 2; eye++)
                    Require(contrast[eye] < hudFullContrast[eye] * .85,
                        "The HUD did not fade after two seconds at slow frame cadence.");
                break;
            case HotbarStep.SlowHidden:
                return new { steps = hotbarChecks };
        }
        return null;

        static long MeasureContrast(HotbarEyePixels eye) => eye.Artwork.Values.Sum(rgb =>
            (long)(Math.Abs((int)(rgb & 255) - 10) + Math.Abs((int)(rgb >> 8 & 255) - 10) +
            Math.Abs((int)(rgb >> 16 & 255) - 10)));
    }

    private long[] hudFadeInContrast = [], hudFullContrast = [];
    private const float HudRecenterYaw = .45f;
    private bool hudRecentered;
    private HotbarBounds[] hudBeforeRecenter = [];

    private object[] CheckDefaultHudDistance(params HotbarEyePixels[] samples)
    {
        var xr = Device.OpenXr!;
        // Project the spec's row center, not the renderer's settings fallback or mesh.
        // Recession is an independent panel setting that the fixture leaves unchanged.
        var specCenter = new Vector3(0, -.6491f, -.30f - MenuPanels.DepthSettings.VrPanelRecessCm * .01f);
        var midpoint = (xr.MenuEye(0).Position + xr.MenuEye(1).Position) * .5f;
        var evidence = new List<object>(samples.Length);
        foreach (var sample in samples)
        {
            int eye = sample.Bounds.Eye;
            var view = xr.MenuEye(eye);
            var (width, height) = xr.EyeExtent(eye);
            var point = Vector3.Transform(specCenter + midpoint - view.Position, Quaternion.Inverse(view.Orientation));
            float left = MathF.Tan(view.AngleLeft), right = MathF.Tan(view.AngleRight);
            float down = MathF.Tan(view.AngleDown), up = MathF.Tan(view.AngleUp);
            float centerX = (point.X / -point.Z - left) / (right - left) * width;
            float expectedAngle = MathF.Atan2(point.Y, -point.Z);
            // Read the bottom edge in a narrow central stripe. Meter and gear
            // pixels above the row cannot move this edge in the retained GL raster.
            int row = sample.Artwork.Keys.Where(pixel => MathF.Abs(pixel % width - centerX) < 12)
                .Select(pixel => pixel / width).DefaultIfEmpty(-1).Min();
            float bottomAngle = MathF.Atan(down + row / (float)height * (up - down));
            float belowCenter = expectedAngle - bottomAngle;
            Require(row >= 0 && belowCenter is >= .005f and <= .085f,
                $"Expected the 30 cm HUD in eye {eye}: bottom row {row}, {belowCenter:F3} rad below the spec center.");
            evidence.Add(new { eye, row, belowCenter });
        }
        return evidence.ToArray();
    }

    private const float HudDefaultGazePitch = -MathF.PI * 63 / 180;
    private static readonly Vector3 hudTargetGaze = Vector3.Transform(-Vector3.UnitZ,
        Quaternion.CreateFromAxisAngle(Vector3.UnitX, HudDefaultGazePitch));

    private static float WallYaw(ClientMain world)
    {
        double z = world.MainCamera.CameraEyePos.Z;
        // Keep the wall nearer than the HUD but out of the player's collision box.
        return z - Math.Floor(z) is >= .3 and <= .5 or > .7 ? 0f : MathF.PI;
    }

    private void PlaceHotbarWall(ClientMain world)
    {
        var camera = world.MainCamera.CameraEyePos;
        var origin = world.EntityPlayer.Pos.AsBlockPos.Copy();
        origin.X = (int)Math.Floor(camera.X);
        origin.Y = (int)Math.Floor(camera.Y);
        origin.Z = (int)Math.Floor(camera.Z) + (world.MainCamera.CameraMatrix[10] > 0 ? -1 : 1);
        var block = world.GetBlock(new AssetLocation("game:rock-granite"));
        Require(block is { BlockId: > 0 }, "Stock granite for the hotbar wall fixture is unavailable.");
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            var pos = origin.AddCopy(x, y, 0);
            if (world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Solid).BlockId != 0 ||
                world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Fluid).BlockId != 0) continue;
            hotbarWall.Add(pos);
            world.BlockAccessor.SetBlock(block.BlockId, pos);
            world.BlockAccessor.MarkBlockDirty(pos);
        }
        Require(hotbarWall.Count != 0, "No empty space for the stock nearby-wall fixture.");
    }

    private static int ChangedBackdrop(HotbarEyePixels current, HotbarEyePixels previous) =>
        current.Backing.Zip(previous.Backing).Count(pair => RgbChanged(pair.First, pair.Second, 12));

    private static int ChangedArtwork(HotbarEyePixels current, HotbarEyePixels previous, float start, float end,
        int threshold = 36)
    {
        var b = current.Bounds;
        const int width = 3504;
        int left = b.Left + (int)((b.Right - b.Left) * start);
        int right = b.Left + (int)((b.Right - b.Left) * end);
        int changed = 0;
        for (int y = b.Top; y <= b.Bottom; y += 2)
        for (int x = left & ~1; x <= right; x += 2)
        {
            int p = y * width + x;
            if (RgbChanged(current.Artwork.GetValueOrDefault(p), previous.Artwork.GetValueOrDefault(p), threshold)) changed++;
        }
        return changed;
    }

    private static uint PackRgb(byte[] bytes, int p) => (uint)(bytes[p] | bytes[p + 1] << 8 | bytes[p + 2] << 16);
    private static bool PixelChanged(byte[] source, byte[] final, int p) => RgbChanged(PackRgb(source, p), PackRgb(final, p), 12);
    private static bool RgbChanged(uint a, uint b, int threshold) =>
        Math.Abs((int)(a & 255) - (int)(b & 255)) > threshold ||
        Math.Abs((int)(a >> 8 & 255) - (int)(b >> 8 & 255)) > threshold ||
        Math.Abs((int)(a >> 16) - (int)(b >> 16)) > threshold;

    private sealed record HotbarEyePixels(HotbarBounds Bounds, Dictionary<int, uint> Artwork, List<uint> Backing);

    private sealed record HotbarBounds(int Eye, int Left, int Top, int Right, int Bottom, int Pixels)
    {
        public int CenterX => (Left + Right) / 2;
        public int CenterY => (Top + Bottom) / 2;
    }
}
