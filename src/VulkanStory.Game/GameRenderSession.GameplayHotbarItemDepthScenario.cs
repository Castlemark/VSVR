using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool GameplayHotbarItemDepthHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_GAMEPLAY_HOTBAR_ITEM_DEPTH_HARNESS") == "1";
    private enum HotbarDepthStep { Empty, Items, Stationary, Counts, SelectMesh, MeshSelectedStationary,
        SelectFallback, FallbackSelectedStationary, StockReference, EyeDrawFailure, NearEyeDrawFailure }
    private HotbarDepthStep hotbarDepthStep;
    private readonly List<object> hotbarDepthEvidence = [];
    private ItemSlot[] hotbarDepthSlots = [];
    private ItemStack?[] hotbarDepthOriginals = [];
    private Block? hotbarDepthBlock;
    private HotbarEyePixels?[] hotbarDepthEmpty = [], hotbarDepthPrevious = [];
    private HotbarEyePixels?[] hotbarStockReference = [];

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
        MenuPanels.HotbarUnsupportedSlotForHarness = hotbarDepthSlots[1];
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
        MenuPanels.HotbarUnsupportedSlotForHarness = null;
        MenuPanels.HotbarRightDrawFailureForHarness = null;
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
        Require(left.Bounds.Pixels > 1000 && right.Bounds.Pixels > 1000 &&
            (stage == HotbarDepthStep.NearEyeDrawFailure || Math.Abs(face) > 40),
            "The final eyes lacked distinct hotbar projections.");
        var evidence = new List<object>();
        if (stage == HotbarDepthStep.Items)
        {
            var mesh = MeasureHotbarItemShift(left, right, hotbarDepthEmpty, 0, (int)face);
            var fallback = MeasureHotbarItemShift(left, right, hotbarDepthEmpty, 1, (int)face);
            var upper = MeasureHotbarItemShift(left, right, hotbarDepthEmpty, 0, (int)mesh.shift, .13f, .43f);
            var lower = MeasureHotbarItemShift(left, right, hotbarDepthEmpty, 0, (int)mesh.shift, .56f, .89f);
            var flatUpper = MeasureHotbarItemShift(left, right, hotbarDepthEmpty, 1, (int)fallback.shift, .13f, .43f);
            var flatLower = MeasureHotbarItemShift(left, right, hotbarDepthEmpty, 1, (int)fallback.shift, .56f, .89f);
            workspaceChecks.Add(new
            {
                scenario = "GameplayHotbarItemDepth/Disparity", status = "measured",
                detail = new { face, meshShift = mesh.shift, meshScore = mesh.score,
                    fallbackShift = fallback.shift, fallbackScore = fallback.score,
                    upperShift = upper.shift, lowerShift = lower.shift, upperScore = upper.score, lowerScore = lower.score,
                    flatUpperShift = flatUpper.shift, flatLowerShift = flatLower.shift }
            });
            // The broad row edges are only a search seed; the matching flat
            // stock item in the next slot is the depth reference.
            double flatVariation = Math.Abs(flatUpper.shift - flatLower.shift);
            Require(mesh.score > .55 && fallback.score > .9 && flatVariation < 1,
                "The fallback did not reproduce a visible stock icon on the slot face in both eyes.");
            Require(Math.Sign(face) * (mesh.shift - fallback.shift) >= 4,
                "The supported item's disparity did not exceed the fallback's: flat or duplicated item eyes.");
            Require(upper.score > .55 && lower.score > .55 &&
                Math.Abs(upper.shift - lower.shift) > flatVariation + .15,
                "The supported item lacked depth variation compared with its flat stock icon.");
        }
        if (stage == HotbarDepthStep.EyeDrawFailure)
        {
            Require(MenuPanels.HotbarDrawFailureInjected, "The fixture did not reach the right-eye projected draw.");
            int[] changed = current.Select((sample, eye) =>
                CompareHotbarDepthRegion(sample!, hotbarStockReference[eye]!, 0, .1f, .9f, .10f, .90f)).ToArray();
            var actual = MeasureHotbarItemShift(left, right, hotbarDepthEmpty, 0, (int)face);
            Require(changed.All(count => count <= 5),
                $"After a right-eye draw failure, expected two stock icons: changed pixels {string.Join("/", changed)}.");
            evidence.Add(new { fallbackShift = actual.shift, fallbackScore = actual.score, changed });
        }
        if (stage == HotbarDepthStep.NearEyeDrawFailure)
            Require(MenuPanels.HotbarDrawFailureInjected,
                "A supported hotbar item did not reach the stereo draw at 10 cm with no panel recession.");
        if (stage is >= HotbarDepthStep.Stationary and <= HotbarDepthStep.FallbackSelectedStationary)
        {
            for (int eye = 0; eye < current.Length; eye++)
            for (int slot = 0; slot < 2; slot++)
            {
                var sample = current[eye]!;
                bool selectionChanged = stage is HotbarDepthStep.SelectMesh or HotbarDepthStep.SelectFallback;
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
                if (stage == HotbarDepthStep.Counts || (stage == HotbarDepthStep.SelectMesh && slot == 0) ||
                    stage == HotbarDepthStep.SelectFallback)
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
            case HotbarDepthStep.MeshSelectedStationary:
                hotbarWorld!.player.InventoryManager.ActiveHotbarSlotNumber = 1;
                break;
            case HotbarDepthStep.FallbackSelectedStationary:
                // Compare bare icons without a stack count or active marker on either fixture.
                SetDepthStacks(1);
                hotbarWorld!.player.InventoryManager.ActiveHotbarSlotNumber = 2;
                MenuPanels.HotbarUnsupportedSlotForHarness = hotbarDepthSlots[0];
                break;
            case HotbarDepthStep.StockReference:
                hotbarStockReference = current;
                MenuPanels.HotbarUnsupportedSlotForHarness = hotbarDepthSlots[1];
                MenuPanels.HotbarRightDrawFailureForHarness = hotbarDepthSlots[0];
                break;
            case HotbarDepthStep.NearEyeDrawFailure:
                return new { steps = hotbarDepthEvidence };
        }
        return null;
    }

    // Fit a horizontal match to the item silhouettes isolated by an empty-slot
    // reference, not the row or its borders. Include both contours in the score.
    private (double shift, double score) MeasureHotbarItemShift(
        HotbarEyePixels left, HotbarEyePixels right, HotbarEyePixels?[] empty, int slot, int face,
        float y0 = .10f, float y1 = .92f)
    {
        var leftShape = ItemShape(left, empty[0]!, slot, y0, y1);
        var rightShape = ItemShape(right, empty[1]!, slot, y0, y1);
        Require(leftShape.Count > 48 && rightShape.Count > 48,
            $"No stock item silhouette in slot {slot}, scan {y0:F2}–{y1:F2}: {leftShape.Count}/{rightShape.Count} pixels.");
        var best = (shift: 0, score: -1d);
        for (int shift = face - 45; shift <= face + 45; shift++)
        {
            double score = Score(shift);
            if (score > best.score) best = (shift, score);
        }
        // Fit the peak between pixel samples.
        double before = Score(best.shift - 1), after = Score(best.shift + 1);
        double curvature = 2 * best.score - before - after;
        return (best.shift + (curvature > 0 ? (after - before) / (2 * curvature) : 0), best.score);

        double Score(int shift) => 2d * leftShape.Count(p => rightShape.Contains(p - shift))
            / (leftShape.Count + rightShape.Count);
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
        var (panel, anchor) = MenuPanels.GameplayHudFaceForHarness(GameplayHudBodyBasis);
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
            var point = panel.ControlPoint(u, v, VrControlDepth.Flat) + panel.Offset;
            var clip = Vector4.Transform(new Vector4(point, 1), vp);
            return (new Vector2(clip.X, clip.Y) / clip.W + Vector2.One) * (size * .5f);
        }
    }
}

internal sealed partial class VrMenuPanels
{
    // The scenario substitutes a missing mesh-depth profile for exactly one stock slot.
    internal ItemSlot? HotbarUnsupportedSlotForHarness { get; set; }
}
