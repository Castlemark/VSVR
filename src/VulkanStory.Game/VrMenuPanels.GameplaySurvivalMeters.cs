using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using static VulkanStory.Render.Vulkan.VulkanDevice;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private const float SurvivalMeterRelief = .05f;
    private static readonly string[] StockSurvivalMeterKeys = ["healthstatbar", "saturationstatbar", "oxygenstatbar"];
    private int gameplaySurvivalMeterArt;
    private PixelRect survivalMeterBounds;
    private PixelRect stabilityGearBounds;
    private readonly SurvivalSurface survivalMeters = new();
    private readonly SurvivalSurface stabilityGear = new();
    private readonly MenuSurface[] gameplayHudSurfaces = new MenuSurface[3];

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

    private ReadOnlySpan<MenuSurface> GameplayHudSurfaces(Matrix4x4 placement)
    {
        gameplayHudSurfaces[0] = new(gameplayHudMesh, gameplayHotbarStereo.Left != 0 ? gameplayHotbarStereo.Left : gameplayHudArt,
            placement, Premultiplied: true, PanelDepth: true, RightEyeTexture: gameplayHotbarStereo.Right);
        int count = 1;
        var relief = placement;
        relief.Translation += -Vector3.Normalize(placement.Translation) * SurvivalMeterRelief;
        Add(survivalMeters, survivalMeterBounds, gameplaySurvivalMeterArt);
        Add(stabilityGear, stabilityGearBounds, gameplayHudArt);
        return gameplayHudSurfaces.AsSpan(0, count);

        void Add(SurvivalSurface surface, PixelRect bounds, int texture)
        {
            if (texture == 0 || !bounds.HasArea) return;
            var row = gameplayHudCrop;
            var rect = new PixelRect(Math.Max(row.Left, bounds.Left), Math.Max(0, bounds.Top),
                Math.Min(row.Right, bounds.Right), Math.Min(row.Top, bounds.Bottom));
            if (!rect.HasArea) return;
            if (surface.Mesh == 0 || surface.Key != (rect, row, gameplayHudMeshWidth))
            {
                if (surface.Mesh != 0) Device.DeleteMesh(surface.Mesh);
                surface.Mesh = 0;
                surface.Key = (rect, row, gameplayHudMeshWidth);
                float scale = gameplayHudMeshWidth / (row.Right - row.Left);
                float x0 = (rect.Left - (row.Left + row.Right) * .5f) * scale;
                float x1 = (rect.Right - (row.Left + row.Right) * .5f) * scale;
                float y0 = ((row.Top + row.Bottom) * .5f - rect.Bottom) * scale;
                float y1 = ((row.Top + row.Bottom) * .5f - rect.Top) * scale;
                float u0 = (float)rect.Left / row.Width, u1 = (float)rect.Right / row.Width;
                float v0 = 1 - (float)rect.Bottom / row.Height, v1 = 1 - (float)rect.Top / row.Height;
                surface.Mesh = Device.CreateMesh(new MeshUploadData
                {
                    VerticesCount = 4, IndicesCount = 6,
                    xyz = [x0, y0, 0, x1, y0, 0, x0, y1, 0, x1, y1, 0],
                    Uv = [u0, v0, u1, v0, u0, v1, u1, v1],
                    Rgba = Enumerable.Repeat(byte.MaxValue, 16).ToArray(),
                    Indices = [0, 1, 2, 1, 3, 2]
                }, staticDraw: true);
            }
            gameplayHudSurfaces[count++] = new(surface.Mesh, texture, relief, Premultiplied: true, PanelDepth: true);
        }
    }

    private void ReleaseGameplaySurvivalMeters()
    {
        if (survivalMeters.Mesh != 0) Device.DeleteMesh(survivalMeters.Mesh);
        if (stabilityGear.Mesh != 0) Device.DeleteMesh(stabilityGear.Mesh);
        survivalMeters.Mesh = stabilityGear.Mesh = 0;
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

    private sealed class SurvivalSurface
    {
        public int Mesh;
        public (PixelRect, (int Width, int Height, int Left, int Top, int Right, int Bottom), float WidthMeters) Key;
    }
}
