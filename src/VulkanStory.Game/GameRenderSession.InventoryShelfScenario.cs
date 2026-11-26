using System.Numerics;
using Vintagestory.API.Client;
using VulkanStory.Render.Vulkan;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private (double Left, double Right)? inventoryShelfEvidence;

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
        draw.Layers.Exists(layer => layer.Button == null && ReferenceEquals(layer.Grid, grid));

    internal (double Left, double Right)? MeasureInventoryShelf(Visuals visuals, GuiDialog dialog,
        GuiElementItemSlotGridBase grid)
    {
        if (!dialogShelfLayers.TryGetValue(dialog, out var draw)) return null;
        int index = draw.Layers.FindIndex(layer => layer.Button == null && ReferenceEquals(layer.Grid, grid));
        if (index < 0) return null;
        var anchor = visuals.Anchor;
        for (int i = index + 1; i < visuals.Panels.Length; i++)
        {
            var surface = visuals.Panels[i];
            if (surface.Texture != draw.Layers[index].Texture) continue;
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
