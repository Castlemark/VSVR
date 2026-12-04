using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private static readonly string[] StockSurvivalMeterKeys = ["healthstatbar", "saturationstatbar", "oxygenstatbar"];
    private const int RowTopPadding = 3, RowBottomPadding = 4;
    private const int MeterFlashPadding = 20, GearHalfWidth = 53, GearHeight = 69;
    private ((int Width, int Height) Extent, PixelRect Row) gameplayHudCrop;
    private int gameplayHudArt, gameplaySurvivalMeterArt;
    private PixelRect survivalMeterBounds, stabilityGearBounds;
    private readonly HudSurface survivalMeters = new();
    private readonly HudSurface stabilityGear = new();

    internal (int Hotbar, int Meters) GameplayHudMirror => (gameplayHudArt, gameplaySurvivalMeterArt);

    private void BeginGameplaySurvivalMeterFrame()
    {
        gameplaySurvivalMeterArt = 0;
        survivalMeterBounds = stabilityGearBounds = default;
    }

    internal void CaptureGameplayHotbar(int eye, (int Width, int Height) extent, ClientMain client,
        HudHotbar hotbar, float delta)
    {
        if (eye != 0) return;
        // Stock dispatch already applied its render gate. Preserve the full capture for the desktop mirror.
        gameplayHudArt = graphics.CaptureGameplayHudArtwork(extent, hotbar, delta, GameGraphicsAdapter.HudCaptureKind.Hotbar);
        if (PauseHidesGameplayHud(client) || client.player?.WorldData.CurrentGameMode == EnumGameMode.Spectator ||
            hotbar.Composers["hotbar"] is not { } artwork ||
            artwork.GetElement("hotbargrid") is not GuiElementItemSlotGridBase { SlotBounds.Length: > 0 } grid)
            return;

        var bounds = artwork.Bounds;
        var slot = grid.SlotBounds[0];
        var row = new PixelRect(
            Math.Clamp((int)Math.Floor(bounds.renderX), 0, extent.Width),
            Math.Clamp((int)Math.Floor(slot.renderY - RowTopPadding), 0, extent.Height),
            Math.Clamp((int)Math.Ceiling(bounds.renderX + bounds.OuterWidth), 0, extent.Width),
            Math.Clamp((int)Math.Ceiling(slot.renderY + slot.OuterHeight + RowBottomPadding), 0, extent.Height));
        if (!row.HasArea) return;

        gameplayHudCrop = (extent, row);
        if (artwork.GetElement("tempStabHoverText") != null)
        {
            // Stock draws the gear behind the row. Its hover element is a presence marker, not its artwork bounds.
            int halfWidth = (int)Math.Ceiling(GuiElement.scaled(GearHalfWidth));
            int height = (int)Math.Ceiling(GuiElement.scaled(GearHeight));
            stabilityGearBounds = new(extent.Width / 2 - halfWidth, row.Top - height,
                extent.Width / 2 + halfWidth, row.Top);
        }
    }

    internal void CaptureGameplaySurvivalMeters(int eye, (int Width, int Height) extent, HudStatbar statbar, float delta)
    {
        if (eye != 0) return;
        gameplaySurvivalMeterArt = graphics.CaptureGameplayHudArtwork(extent, statbar, delta, GameGraphicsAdapter.HudCaptureKind.SurvivalMeters);
        if (statbar.Composers["statbar"] is not { } composer) return;
        double pad = GuiElement.scaled(MeterFlashPadding);
        foreach (var key in StockSurvivalMeterKeys)
        {
            if (composer.GetElement(key) is not GuiElementStatbar meter) continue;
            var b = meter.Bounds;
            survivalMeterBounds = survivalMeterBounds.Combine(new((int)Math.Floor(b.renderX - pad),
                (int)Math.Floor(b.renderY - pad), (int)Math.Ceiling(b.renderX + b.OuterWidth + pad),
                (int)Math.Ceiling(b.renderY + b.OuterHeight + pad)));
        }
    }

    private PixelRect CropHudMeter(PixelRect meter)
    {
        var row = gameplayHudCrop.Row;
        return new(Math.Max(row.Left, meter.Left), Math.Max(0, meter.Top),
            Math.Min(row.Right, meter.Right), Math.Min(row.Top, meter.Bottom));
    }

    internal readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
    {
        public bool HasArea => Right > Left && Bottom > Top;

        public PixelRect Combine(PixelRect other) => HasArea
            ? new(Math.Min(Left, other.Left), Math.Min(Top, other.Top),
                Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom))
            : other;
    }
}
