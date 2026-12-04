using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool GameplayHotbarHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_GAMEPLAY_HOTBAR_HARNESS") == "1";
    private readonly HotbarEyePixels?[] hotbarEyes = new HotbarEyePixels?[2];
    private readonly List<object> hotbarChecks = [];
    private enum HotbarStep { Empty, Icon, Count, Selection, HeadTurn, CharacterTurn, BeforeWall, NearWall, Smaller, Farther, Higher, Nearest }
    private HotbarStep hotbarStep;
    private int hotbarFrames;
    private ClientMain? hotbarWorld;
    private ItemSlot? fixtureSlot;
    private ItemStack? originalStack;
    private int originalHotbarSelection;
    private float originalHotbarYaw;
    private readonly List<BlockPos> hotbarWall = [];
    private HotbarEyePixels?[] previousHotbarEyes = [];
    private HotbarEyePixels?[] turnedHeadEyes = [];

    private RendererSettings GameplayHotbarScenarioSettings(RendererSettings settings)
    {
        var defaults = new RendererSettings();
        return settings with
        {
            VrHudWidthCm = hotbarStep >= HotbarStep.Smaller ? 55 : defaults.VrHudWidthCm,
            VrHudDistanceCm = hotbarStep == HotbarStep.Nearest ? 10 : hotbarStep >= HotbarStep.Farther ? 80 : 65,
            VrHudDropDegrees = hotbarStep >= HotbarStep.Higher ? 0 : defaults.VrHudDropDegrees
        };
    }

    private void PrepareGameplayHotbarScenario(ClientMain world)
    {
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
        if (!(GameplayHotbarHarness || GameplayHotbarItemDepthHarness) ||
            !workspaceStageStarted || headlessDone || hotbarFrames < SettleFrames) return null;
        // The item fixture tests decoration pixels over a known constant
        // backdrop, so time-varying scene color cannot pass those assertions.
        if (GameplayHotbarItemDepthHarness)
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
        Require(left.Bounds.Pixels > 1000 && right.Bounds.Pixels > 1000, "Stock hotbar absent from the final stereo eyes.");
        // A wide arc can fill both views at 10 cm; clipped bounds no longer measure disparity.
        if (hotbarStep == HotbarStep.Nearest)
            Require(ChangedArtwork(left, right, .25f, .75f) > 1000,
                "The clipped eyes show the same hotbar artwork.");
        else
            Require(Math.Abs(left.Bounds.CenterX - right.Bounds.CenterX) > 40,
                "The two final eyes do not have distinct hotbar projections.");
        if (hotbarStep is HotbarStep.Empty or HotbarStep.HeadTurn or HotbarStep.Higher)
        {
            var (panel, placement, _) = MenuPanels.GameplayHudFaceForHarness(GameplayHudBodyBasis);
            var center = Vector3.Transform(panel.ControlPoint(.5f, .5f, VrControlDepth.Flat), placement);
            var normal = Vector3.TransformNormal(Vector3.UnitZ, placement);
            Require(Vector3.Dot(normal, Vector3.Normalize(-center)) > .9999f,
                "The hotbar face does not point toward the neutral eye midpoint.");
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
                case HotbarStep.Smaller:
                case HotbarStep.Farther:
                    int width = bounds.Right - bounds.Left;
                    int previousWidth = previous!.Bounds.Right - previous.Bounds.Left;
                    Require(width < previousWidth * .85f,
                        $"Changing HUD {hotbarStep} did not shrink its projection in eye {eye}: {previousWidth} → {width}.");
                    details.Add(width);
                    break;
                case HotbarStep.Higher:
                    Require(bounds.CenterY > previous!.Bounds.CenterY + 120,
                        $"Vertical position did not raise the hotbar in eye {eye}.");
                    break;
                case HotbarStep.Nearest:
                    Require(bounds.Left <= 2 || bounds.Right >= 3500,
                        $"Expected the full-width curved hotbar to reach the eye {eye} image edge at 10 cm: {bounds}.");
                    break;
            }
        }
        if (hotbarStep is HotbarStep.Smaller or HotbarStep.Farther)
        {
            int disparity = Math.Abs(left.Bounds.CenterX - right.Bounds.CenterX);
            int previousDisparity = Math.Abs(previousHotbarEyes[0]!.Bounds.CenterX - previousHotbarEyes[1]!.Bounds.CenterX);
            // The asymmetric eye projections contribute a fixed offset; compare the pixel shift, not its ratio.
            Require(hotbarStep == HotbarStep.Smaller
                    ? Math.Abs(disparity - previousDisparity) <= 16
                    : previousDisparity - disparity >= 15,
                $"Unexpected stereo disparity after {hotbarStep}: {previousDisparity} → {disparity}.");
            details.Add(disparity);
        }
        var evidence = new { step = hotbarStep.ToString(), left = left.Bounds, right = right.Bounds, changed = details };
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
            case HotbarStep.Nearest:
                return new { steps = hotbarChecks };
        }
        return null;
    }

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

    private static int ChangedArtwork(HotbarEyePixels current, HotbarEyePixels previous, float start, float end)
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
            if (RgbChanged(current.Artwork.GetValueOrDefault(p), previous.Artwork.GetValueOrDefault(p), 36)) changed++;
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
