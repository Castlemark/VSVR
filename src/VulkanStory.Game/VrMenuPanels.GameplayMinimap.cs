using System.Numerics;
using System.Runtime.InteropServices;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using static VulkanStory.Render.Vulkan.VulkanDevice;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private const float MinimapWidth = .30f;
    private readonly HudSurface minimapFace = new(), minimapBacking = new();
    private readonly List<MenuSurface> minimapSurfaces = [];
    private readonly List<VrMapAnnotationCapture.Icon> minimapIcons = [];
    private (GuiDialogWorldMap Dialog, (int Width, int Height) Extent, float Delta)? minimapRequest;
    internal bool HasMinimapRequest => minimapRequest.HasValue;
    private (int Texture, (int Width, int Height) Extent, PixelRect Crop, GuiDialogWorldMap? Dialog,
        GuiElementMap? Map, Vector4 Viewport) minimapArt;
    internal int GameplayMinimapMirror { get; private set; }

    internal void ObserveGameplayMinimap((int Width, int Height) extent, ClientMain client,
        GuiDialogWorldMap dialog, float delta)
    {
        minimapRequest = (dialog, extent, delta);
        if (!dialog.IsOpened() || PauseHidesGameplayHud(client)) return;
        var settings = client.api.Settings.Bool;
        // Stock initially opens the minimap even if the user's profile has no explicit setting yet.
        if (settings.Exists("showMinimapHud") && !settings["showMinimapHud"]) return;
        if (dialog.SingleComposer is not { } artwork || artwork.GetElement("mapElem") is not GuiElementMap map)
            return;

        var bounds = artwork.Bounds;
        var crop = new PixelRect(
            Math.Clamp((int)Math.Floor(bounds.renderX), 0, extent.Width),
            Math.Clamp((int)Math.Floor(bounds.renderY), 0, extent.Height),
            Math.Clamp((int)Math.Ceiling(bounds.renderX + bounds.OuterWidth), 0, extent.Width),
            Math.Clamp((int)Math.Ceiling(bounds.renderY + bounds.OuterHeight), 0, extent.Height));
        if (!crop.HasArea) return;
        minimapArt = (0, extent, crop, dialog, map, default);
    }

    internal void CaptureRequestedMinimap(HudView view, HudLayout layout, bool forceVisible, bool captureMirror)
    {
        if (minimapRequest is not { } request) return;
        minimapRequest = null;
        var (dialog, extent, delta) = request;
        if (captureMirror)
            GameplayMinimapMirror = graphics.CaptureGameplayHudArtwork(extent, dialog, delta,
                GameGraphicsAdapter.HudCaptureKind.MinimapMirror);
        if (minimapArt.Dialog != dialog || SampleGameplayHud(view, layout, forceVisible) <= 0) return;
        minimapArt.Texture = graphics.CaptureGameplayHudArtwork(extent, dialog, delta,
            GameGraphicsAdapter.HudCaptureKind.Minimap, minimapIcons.Add);
        var map = dialog.SingleComposer?.GetElement("mapElem") as GuiElementMap ?? minimapArt.Map!;
        var viewport = map.Bounds;
        minimapArt.Viewport = new((float)viewport.renderX, (float)viewport.renderY,
            (float)(viewport.renderX + viewport.InnerWidth), (float)(viewport.renderY + viewport.InnerHeight));
        CaptureMapView(dialog, map);
    }

    private HudLayer StackedMinimapFace(HudLayout layout)
    {
        var (image, _, crop, _, _, _) = minimapArt;
        var (panel, placement) = layout.PlaceCompanion(crop, MinimapWidth, HudStackEdge(layout, above: false),
            PanelRaise - PanelRecess, PanelRecess, above: false);
        return new(minimapFace, crop, image, panel, placement);
    }

    internal PreparedHud PrepareGameplayMinimap(HudView view, HudLayout layout, float opacity, ClientMain? client,
        VrMapHeightCapture? heights, Func<int, int, ushort[]?>? fixture)
    {
        var (image, extent, crop, dialog, _, viewport) = minimapArt;
        if (image == 0 || dialog == null || opacity <= 0) return default;
        var face = StackedMinimapFace(layout);
        if (DialogWorkspaceHarness.Enabled) MinimapFaceForHarness = HarnessHudFace(face, view);

        minimapSurfaces.Clear();
        float thickness = PanelThickness;
        if (thickness > 0)
            minimapSurfaces.Add(BuildHudSurface(face with { Surface = minimapBacking, Texture = GameplayHudBackingTexture() },
                extent, thickness, opacity));
        var surface = BuildHudSurface(face, extent, 0, opacity);
        var mapSize = new Vector2(viewport.Z - viewport.X, viewport.W - viewport.Y);
        if (client?.EntityPlayer is { } player && float.IsFinite(player.Pos.Yaw) &&
            mapSize.X > 1 && mapSize.Y > 1)
        {
            // Turn the map and its directional markers together to face the far edge.
            float rasterYaw = player.Pos.Yaw - MathF.PI;
            var displayToMap = HeadingUpMinimapSampling(mapSize, rasterYaw);
            if (!Matrix3x2.Invert(displayToMap, out var mapToDisplay))
                throw new InvalidOperationException("Heading-up minimap sampling is not invertible.");
            surface = surface with { MapSampling = new(
                new(viewport.X / extent.Width, 1 - viewport.W / extent.Height,
                    viewport.Z / extent.Width, 1 - viewport.Y / extent.Height),
                displayToMap, mapToDisplay, rasterYaw) };
        }
        var frame = surface;
        if (client?.Api is ICoreClientAPI api)
            surface = WithMinimapTerrain(surface, face.Panel, dialog, viewport, crop, extent, api, heights, fixture);
        if (surface.HeightField.HasValue && surface.MapSampling is { } sampling)
        {
            minimapSurfaces.Add(frame with { MapSampling = sampling with { Region = MenuMapRegion.Frame } });
            surface = surface with { MapSampling = sampling with { Region = MenuMapRegion.Relief } };
        }
        minimapSurfaces.Add(surface);
        var origin = new Vector2(crop.Left, crop.Top);
        var size = new Vector2(face.Panel.Extent.Width, face.Panel.Extent.Height);
        var min = (new Vector2(viewport.X, viewport.Y) - origin) / size;
        var max = (new Vector2(viewport.Z, viewport.W) - origin) / size;
        AddMapPins(dialog, face.Panel, surface, minimapIcons, origin, min, max, minimapSurfaces);
        return new(CollectionsMarshal.AsSpan(minimapSurfaces), view.Anchor);
    }

    private static Matrix3x2 HeadingUpMinimapSampling(Vector2 size, float yaw)
    {
        // Fit the display diagonal in the source's shorter side, with a half-pixel sampling inset.
        float scale = (MathF.Min(size.X, size.Y) - 1) / size.Length();
        return Matrix3x2.CreateTranslation(-.5f, -.5f) * Matrix3x2.CreateScale(size * scale) *
            Matrix3x2.CreateRotation(-yaw) * Matrix3x2.CreateScale(Vector2.One / size) *
            Matrix3x2.CreateTranslation(.5f, .5f);
    }

    private void ReleaseGameplayMinimap()
    {
        minimapRequest = null;
        minimapArt = default;
        minimapSurfaces.Clear();
        minimapIcons.Clear();
        ReleaseHudSurface(minimapFace);
        ReleaseHudSurface(minimapBacking);
        ReleaseMinimapTerrain();
    }
}
