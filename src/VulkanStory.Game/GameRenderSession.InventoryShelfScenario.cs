using System.Numerics;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private (double Left, double Right)? inventoryShelfEvidence;
    private int stereoItemPixels;

    private object RequireCreativeShelfEvidence()
    {
        Require(inventoryShelfEvidence is { } evidence && evidence.Left - evidence.Right > .00005,
            "The clipped Creative grid lacked visible shelf disparity in the submitted stereo pair.");
        Require(stereoItemPixels >= 16, "Creative item models did not produce different left/right shelf pixels.");
        var (left, right) = inventoryShelfEvidence!.Value;
        return new { left, right, disparity = left - right, stereoItemPixels };
    }

    private bool WorkspaceInventoryShelfScenario => DialogWorkspaceHarness.InventoryShelf && workspaceStage is
        WorkspaceScenario.Chest or WorkspaceScenario.Take or WorkspaceScenario.MoveToInventory or
        WorkspaceScenario.Retake or WorkspaceScenario.Return;

    private void RecordInventoryShelf(VrMenuPanels.Visuals visuals)
    {
        if (!WorkspaceInventoryShelfScenario || !workspaceStageStarted || inventoryShelfEvidence != null) return;
        var target = workspaceStage switch
        {
            WorkspaceScenario.Take => (workspaceChest!, chestSlot.Grid),
            WorkspaceScenario.Return => (workspaceChest!, returnSlot.Grid),
            WorkspaceScenario.MoveToInventory or WorkspaceScenario.Retake => (workspaceInventory!, inventorySlot.Grid),
            _ => default
        };
        if (target.Item1 != null)
            inventoryShelfEvidence = MenuPanels.MeasureInventoryShelf(visuals, target.Item1, target.Item2);
    }

    private object? RequireInventoryShelfEvidence()
    {
        if (!WorkspaceInventoryShelfScenario) return null;
        Require(inventoryShelfEvidence is { } evidence && evidence.Left - evidence.Right > .00005,
            $"{workspaceStage}: stock grid lacked visible shelf disparity in the submitted stereo pair.");
        Require(fixture!.NoDroppedStackOnServer(), $"{workspaceStage}: the tagged stack dropped into the world.");
        var (left, right) = inventoryShelfEvidence!.Value;
        return new { left, right, disparity = left - right, noDroppedStack = true };
    }
}

internal sealed partial class VrMenuPanels
{
    internal bool HasInventoryShelf(GuiDialog dialog, GuiElementItemSlotGridBase grid) =>
        dialogShelfLayers.TryGetValue(dialog, out var draw) &&
        draw.Layers.Exists(layer => layer.Widget == null && ReferenceEquals(layer.Grid, grid));

    internal int MeasureStereoItemPixels(GuiDialog dialog, GuiElementItemSlotGridBase grid)
    {
        var layer = dialogShelfLayers[dialog].Layers.Find(layer => layer.Widget == null && ReferenceEquals(layer.Grid, grid));
        return MeasureStereoLayerPixels(layer);
    }

    internal int MeasureStereoPreviewPixels(GuiDialog dialog) =>
        dialogShelfLayers.TryGetValue(dialog, out var draw) ?
            draw.Layers.Where(layer => layer.Preview).Sum(MeasureStereoLayerPixels) : 0;

    private int MeasureStereoLayerPixels(ShelfLayer layer)
    {
        if (layer.Stereo.RightEye == 0) return 0;
        var left = Device.ReadTextureForParity(layer.Preview ? layer.Texture : layer.Stereo.Items)
            ?? throw new InvalidOperationException("Could not read the left shelf.");
        var right = Device.ReadTextureForParity(layer.Stereo.RightEye)
            ?? throw new InvalidOperationException("Could not read the right shelf.");
        int changed = 0;
        for (int i = 0; i < left.Bytes!.Length; i += 4)
        {
            if (layer.Clip is { } clip && (left.Bytes[i + 3] != 0 || right.Bytes![i + 3] != 0) &&
                (i / 4 % left.Width < clip.X || i / 4 % left.Width >= clip.Z ||
                left.Height - 1 - i / 4 / left.Width < clip.Y || left.Height - 1 - i / 4 / left.Width >= clip.W))
                throw new InvalidOperationException("Stereo shelf artwork escaped the stock viewport clip.");
            if (Math.Abs(left.Bytes[i] - right.Bytes![i]) > 4 ||
                Math.Abs(left.Bytes[i + 1] - right.Bytes[i + 1]) > 4 ||
                Math.Abs(left.Bytes[i + 2] - right.Bytes[i + 2]) > 4 ||
                Math.Abs(left.Bytes[i + 3] - right.Bytes[i + 3]) > 4) changed++;
        }
        return changed;
    }

    internal (double Left, double Right)? MeasureInventoryShelf(Visuals visuals, GuiDialog dialog,
        GuiElementItemSlotGridBase grid)
    {
        if (!dialogShelfLayers.TryGetValue(dialog, out var draw)) return null;
        int index = draw.Layers.FindIndex(layer => layer.Widget == null && ReferenceEquals(layer.Grid, grid));
        if (index < 0) return null;
        var gridLayer = draw.Layers[index];
        int chrome = gridLayer.Stereo.Chrome != 0 ? gridLayer.Stereo.Chrome : gridLayer.Texture;
        var anchor = visuals.Anchor;
        for (int i = index + 1; i < visuals.Panels.Length; i++)
        {
            var surface = visuals.Panels[i];
            if (surface.Texture != chrome) continue;
            if (surface.Shadow == null) throw new InvalidOperationException("The stock inventory shelf did not cast a shadow.");
            if (gridLayer.Stereo.Items != 0)
            {
                bool found = false;
                foreach (var item in visuals.Panels[(i + 1)..])
                    found |= item.Texture == gridLayer.Stereo.Items &&
                        item.RightEyeTexture == gridLayer.Stereo.RightEye && !item.PanelDepth;
                if (!found)
                    throw new InvalidOperationException("The stock inventory mesh was not projected after its shelf chrome.");
            }
            var flat = surface with { Mesh = visuals.Panels[i - index - 1].Mesh };
            return (Center(0, surface) - Center(0, flat), Center(1, surface) - Center(1, flat));
        }
        return null;

        double Center(int eye, VulkanDevice.MenuSurface surface)
        {
            Device.SelectOpenXrCompositionScratch(eye);
            try
            {
                Device.DrawMenuProjection(eye, [surface], Vector4.Zero, anchor);
                var image = Device.ReadTextureForParity(Device.DefaultColorTextureId)
                    ?? throw new InvalidOperationException("Could not read the projected inventory shelf.");
                var bytes = image.Bytes!;
                long xSum = 0, alphaSum = 0;
                for (int i = 3, pixel = 0; i < bytes.Length; i += 4, pixel++)
                {
                    alphaSum += bytes[i];
                    xSum += (long)bytes[i] * (pixel % image.Width);
                }
                if (alphaSum == 0) throw new InvalidOperationException($"Eye {eye}: the stock grid capture was empty.");
                return (double)xSum / alphaSum / image.Width;
            }
            finally { Device.SelectOpenXrCompositionScratch(null); }
        }
    }
}
