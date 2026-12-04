using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool GameplayHotbarItemDepthHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_GAMEPLAY_HOTBAR_ITEM_DEPTH_HARNESS") == "1";
    private enum HotbarDepthStep { Empty, Items, Stationary, Counts, SelectFirst, FirstSelectedStationary,
        SelectSecond, SecondSelectedStationary, StockReference, ZeroLift }
    private HotbarDepthStep hotbarDepthStep;
    private readonly List<object> hotbarDepthEvidence = [];
    private ItemSlot[] hotbarDepthSlots = [];
    private ItemStack?[] hotbarDepthOriginals = [];
    private Block? hotbarDepthBlock;
    private HotbarEyePixels?[] hotbarDepthEmpty = [], hotbarDepthPrevious = [];

    private void PrepareGameplayHotbarItemDepthScenario(ClientMain world)
    {
        var manager = world.player.InventoryManager;
        var inventory = manager.GetHotbarInventory() ?? throw new InvalidOperationException("No stock hotbar inventory.");
        hotbarDepthBlock = world.GetBlock(new AssetLocation("game:rock-granite"));
        Require(hotbarDepthBlock is { BlockId: > 0 }, "No stock granite block.");
        hotbarDepthSlots =
        [
            inventory[0] ?? throw new InvalidOperationException("No stock hotbar slot 1."),
            inventory[1] ?? throw new InvalidOperationException("No stock hotbar slot 2.")
        ];
        hotbarDepthOriginals = hotbarDepthSlots.Select(slot => slot.Itemstack).ToArray();
        hotbarWorld = world;
        originalHotbarSelection = manager.ActiveHotbarSlotNumber;
        originalHotbarYaw = world.mouseYaw;
        SetDepthStacks(0);
        manager.ActiveHotbarSlotNumber = 2;
    }

    private void SetDepthStacks(int count)
    {
        foreach (var slot in hotbarDepthSlots)
        {
            slot.Itemstack = count == 0 ? null : new ItemStack(hotbarDepthBlock!, count);
            slot.MarkDirty();
        }
    }

    private void RestoreGameplayHotbarItemDepthScenario()
    {
        if (hotbarWorld is not { } world) return;
        hotbarWorld = null;
        for (int i = 0; i < hotbarDepthSlots.Length; i++)
        {
            hotbarDepthSlots[i].Itemstack = hotbarDepthOriginals[i];
            hotbarDepthSlots[i].MarkDirty();
        }
        world.player.InventoryManager.ActiveHotbarSlotNumber = originalHotbarSelection;
    }

    private object? ObserveGameplayHotbarItemDepthScenario()
    {
        hotbarFrames++;
        if (hotbarEyes[0] is not { } left || hotbarEyes[1] is not { } right) return null;
        var current = hotbarEyes.ToArray();
        var stage = hotbarDepthStep;
        float face = left.Bounds.Left - right.Bounds.Left;
        Require(left.Bounds.Pixels > 1000 && right.Bounds.Pixels > 1000 && Math.Abs(face) > 40,
            "The final eyes lacked distinct hotbar projections.");
        var evidence = new List<object>();
        if (stage == HotbarDepthStep.ZeroLift)
        {
            for (int eye = 0; eye < current.Length; eye++)
            for (int slot = 0; slot < 2; slot++)
            {
                int changed = CompareHotbarDepthRegion(current[eye]!, hotbarDepthPrevious[eye]!, slot, 0, 1, 0, 1);
                int itemPixels = ItemShape(current[eye]!, hotbarDepthEmpty[eye]!, slot, .15f, .70f).Count;
                Require(itemPixels > 100, $"The stock icon was missing in slot {slot}, eye {eye}.");
                Require(changed <= 5, $"Inventory lift changed the hotbar icon in slot {slot}, eye {eye}: {changed} pixels.");
                evidence.Add(new { eye, slot, changed, itemPixels });
            }
        }
        if (stage is >= HotbarDepthStep.Stationary and <= HotbarDepthStep.SecondSelectedStationary)
        {
            for (int eye = 0; eye < current.Length; eye++)
            for (int slot = 0; slot < 2; slot++)
            {
                var sample = current[eye]!;
                bool selectionChanged = stage is HotbarDepthStep.SelectFirst or HotbarDepthStep.SelectSecond;
                var previous = hotbarDepthPrevious[eye]!;
                // Measure stationarity with unchanged stock chrome and stack text.
                int? itemChanges = selectionChanged || stage == HotbarDepthStep.Counts ? null :
                    CompareHotbarDepthRegion(sample, previous, slot, .24f, .76f, .19f, .59f);
                Require(itemChanges is null or <= 5, $"Item in slot {slot}, eye {eye} animated at {stage}: {itemChanges}.");
                int itemPixels = ItemShape(sample, hotbarDepthEmpty[eye]!, slot, .15f, .70f).Count;
                Require(itemPixels > 100, $"Item in slot {slot}, eye {eye} was obscured at {stage}: {itemPixels}.");
                int decorationChanges = stage == HotbarDepthStep.Counts
                    ? CompareHotbarDepthRegion(sample, previous, slot, .47f, 1f, .59f, .96f)
                    : CompareHotbarDepthRegion(sample, previous, slot, 0, 1, 0, .25f);
                evidence.Add(new { eye, slot, itemChanges, itemPixels, decorationChanges });
                if (stage == HotbarDepthStep.Counts || (stage == HotbarDepthStep.SelectFirst && slot == 0) ||
                    stage == HotbarDepthStep.SelectSecond)
                    Require(decorationChanges >= 8,
                        $"Missing stock {stage} pixels in slot {slot}, eye {eye}: {decorationChanges}.");
            }
        }
        var detail = new { stage = stage.ToString(), left = left.Bounds, right = right.Bounds, evidence };
        hotbarDepthEvidence.Add(detail);
        workspaceChecks.Add(new { scenario = $"GameplayHotbarItemDepth/{stage}", status = "pass", detail });
        hotbarDepthPrevious = current;
        Array.Clear(hotbarEyes);
        hotbarFrames = 0;
        switch (hotbarDepthStep++)
        {
            case HotbarDepthStep.Empty:
                hotbarDepthEmpty = current;
                SetDepthStacks(1);
                break;
            case HotbarDepthStep.Counts:
                hotbarWorld!.player.InventoryManager.ActiveHotbarSlotNumber = 0;
                break;
            case HotbarDepthStep.Stationary:
                SetDepthStacks(27);
                break;
            case HotbarDepthStep.FirstSelectedStationary:
                hotbarWorld!.player.InventoryManager.ActiveHotbarSlotNumber = 1;
                break;
            case HotbarDepthStep.SecondSelectedStationary:
                // Compare bare icons without a stack count or active marker on either fixture.
                SetDepthStacks(1);
                hotbarWorld!.player.InventoryManager.ActiveHotbarSlotNumber = 2;
                break;
            case HotbarDepthStep.ZeroLift:
                return new { steps = hotbarDepthEvidence };
        }
        return null;
    }

    private HashSet<int> ItemShape(HotbarEyePixels eye, HotbarEyePixels empty, int slot, float y0, float y1)
    {
        var shape = new HashSet<int>();
        ForHotbarDepthRegion(eye, slot, 0, 1, y0, y1, p =>
        {
            if (RgbChanged(eye.Artwork.GetValueOrDefault(p), empty.Artwork.GetValueOrDefault(p), 44)) shape.Add(p);
        });
        return shape;
    }

    private int CompareHotbarDepthRegion(HotbarEyePixels eye, HotbarEyePixels previous, int slot,
        float x0, float x1, float y0, float y1)
    {
        int changed = 0;
        ForHotbarDepthRegion(eye, slot, x0, x1, y0, y1, p =>
        {
            if (RgbChanged(eye.Artwork.GetValueOrDefault(p), previous.Artwork.GetValueOrDefault(p), 44)) changed++;
        });
        return changed;
    }

    private void ForHotbarDepthRegion(HotbarEyePixels eye, int slot, float x0, float x1, float y0, float y1,
        Action<int> sample)
    {
        // Stock 850 px row: numbered slots start ~110 px from the left with ~56 px pitch.
        float start = .129f + slot * .067f;
        var (panel, placement, anchor) = MenuPanels.GameplayHudFaceForHarness(GameplayHudBodyBasis);
        var xr = Device.OpenXr!;
        int size = xr.EyeExtent(eye.Bounds.Eye).Width;
        var vp = VulkanDevice.MenuViewProjection(xr.MenuEye(eye.Bounds.Eye), anchor);
        var a = Project(start + x0 * .065f, y0);
        var b = Project(start + x1 * .065f, y1);
        int left = Math.Clamp((int)MathF.Min(a.X, b.X), 0, size - 1);
        int right = Math.Clamp((int)MathF.Max(a.X, b.X), 0, size - 1);
        int top = Math.Clamp((int)MathF.Min(a.Y, b.Y), 0, size - 1) & ~1;
        int bottom = Math.Clamp((int)MathF.Max(a.Y, b.Y), 0, size - 1);
        for (int y = top; y <= bottom; y += 2)
        for (int x = left; x <= right; x++)
            sample(y * size + x);

        Vector2 Project(float u, float v)
        {
            var point = Vector3.Transform(panel.ControlPoint(u, v, VrControlDepth.Flat), placement);
            var clip = Vector4.Transform(new Vector4(point, 1), vp);
            return (new Vector2(clip.X, clip.Y) / clip.W + Vector2.One) * (size * .5f);
        }
    }
}
