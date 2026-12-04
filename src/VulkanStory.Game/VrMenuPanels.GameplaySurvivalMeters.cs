using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using static VulkanStory.Render.Vulkan.VulkanDevice;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private static readonly string[] StockSurvivalMeterKeys = ["healthstatbar", "saturationstatbar", "oxygenstatbar"];
    private int gameplaySurvivalMeterArt;
    private PixelRect survivalMeterBounds;
    private PixelRect stabilityGearBounds;
    private readonly HudSurface survivalMeters = new();
    private readonly HudSurface stabilityGear = new();
    private readonly MenuSurface[] gameplayHudSurfaces = new MenuSurface[4];

    internal int GameplaySurvivalMeterMirror => gameplaySurvivalMeterArt;

    private void BeginGameplaySurvivalMeterFrame()
    {
        gameplaySurvivalMeterArt = 0;
        survivalMeterBounds = stabilityGearBounds = default;
    }

    internal void CaptureGameplaySurvivalMeters(int eye, (int Width, int Height) extent, HudStatbar statbar, float delta)
    {
        if (eye != 0) return;
        int previous = graphics.Stated.UiImageFramebuffer;
        var viewport = graphics.Stated.Viewport;
        var scissor = graphics.Stated.Scissor;
        bool scissorEnabled = graphics.Stated.ScissorEnabled;
        try
        {
            gameplaySurvivalMeterArt = graphics.BeginGameplaySurvivalMeterCapture(extent);
            statbar.OnRenderGUI(delta);
        }
        finally
        {
            graphics.SelectWorldDialogFramebuffer(previous);
            graphics.Stated.Viewport = viewport;
            graphics.Stated.Scissor = scissor;
            graphics.Stated.ScissorEnabled = scissorEnabled;
        }

        if (statbar.Composers["statbar"] is not { } composer) return;
        foreach (var key in StockSurvivalMeterKeys)
        {
            if (composer.GetElement(key) is not GuiElementStatbar meter) continue;
            var b = meter.Bounds;
            // Preserve the stock flash. Crop away tooltips and keep the strip
            // above the row, where it cannot cover counts or selection.
            double pad = GuiElement.scaled(20);
            var rect = new PixelRect((int)Math.Floor(b.renderX - pad), (int)Math.Floor(b.renderY - pad),
                (int)Math.Ceiling(b.renderX + b.OuterWidth + pad),
                (int)Math.Ceiling(b.renderY + b.OuterHeight + pad));
            survivalMeterBounds = survivalMeterBounds.Combine(rect);
        }
    }

    private void LocateGameplayStabilityGear(GuiComposer hotbar, int width, int rowTop)
    {
        // The stock gear is already drawn behind the hotbar. Expose only its
        // upper segment; the part behind slots stays in the source row image.
        if (hotbar.GetElement("tempStabHoverText") == null) return;
        int halfWidth = (int)Math.Ceiling(GuiElement.scaled(53));
        int height = (int)Math.Ceiling(GuiElement.scaled(69));
        stabilityGearBounds = new(width / 2 - halfWidth, rowTop - height, width / 2 + halfWidth, rowTop);
    }

    private ReadOnlySpan<MenuSurface> GameplayHudSurfaces()
    {
        var row = gameplayHudCrop;
        var bounds = new PixelRect(row.Left, row.Top, row.Right, row.Bottom);
        int count = 0;
        var tilt = GameplayHudTilt;
        if (PanelThickness > 0)
            Add(gameplayHudBacking, bounds, GameplayHudBackingTexture(), PanelThickness);
        Add(gameplayHudFace, bounds, gameplayHudArt, 0);
        AddMeters(survivalMeters, survivalMeterBounds, gameplaySurvivalMeterArt);
        AddMeters(stabilityGear, stabilityGearBounds, gameplayHudArt);
        return gameplayHudSurfaces.AsSpan(0, count);

        void AddMeters(HudSurface surface, PixelRect meter, int texture)
        {
            Add(surface, CropHudMeter(meter), texture, 0);
        }

        void Add(HudSurface surface, PixelRect rect, int texture, float thickness)
        {
            if (texture == 0 || !rect.HasArea) return;
            var (geometry, yaw) = GameplayHudGeometry(row, rect, -PanelRecess);
            var placement = Matrix4x4.CreateRotationY(yaw) * geometry.PanelTransform * tilt;
            gameplayHudSurfaces[count++] = new(GameplayHudMesh(surface, geometry, rect, (row.Width, row.Height), thickness),
                texture, placement, Premultiplied: true, PanelDepth: true, Opacity: gameplayHudOpacity);
        }
    }

    private PixelRect CropHudMeter(PixelRect meter)
    {
        var row = gameplayHudCrop;
        return new(Math.Max(row.Left, meter.Left), Math.Max(0, meter.Top),
            Math.Min(row.Right, meter.Right), Math.Min(row.Top, meter.Bottom));
    }

    private void ReleaseGameplaySurvivalMeters()
    {
        ReleaseHudSurface(survivalMeters);
        ReleaseHudSurface(stabilityGear);
        graphics.ReleaseGameplaySurvivalMeterCapture();
    }

    private readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
    {
        public bool HasArea => Right > Left && Bottom > Top;

        public PixelRect Combine(PixelRect other) => HasArea
            ? new(Math.Min(Left, other.Left), Math.Min(Top, other.Top),
                Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom))
            : other;
    }

}
