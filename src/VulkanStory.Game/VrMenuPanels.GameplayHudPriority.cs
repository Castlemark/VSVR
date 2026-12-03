using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private static readonly Type? StockPauseDialog =
        typeof(ClientMain).Assembly.GetType("Vintagestory.Client.NoObf.GuiDialogEscapeMenu");

    // Stock Pause owns its nested pages too, including in sessions where it
    // does not pause simulation. Other dialogs do not suppress the HUD.
    private static bool PauseHidesGameplayHud(ClientMain client) =>
        StockPauseDialog is { } pause && client.api.OpenedGuis.Any(dialog => pause.IsInstanceOfType(dialog));
}
