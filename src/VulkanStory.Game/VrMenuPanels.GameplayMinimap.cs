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
    private HudFade minimapFixtureFade;
    private (int Texture, (int Width, int Height) Extent, PixelRect Crop, GuiDialogWorldMap? Dialog,
        Vector4 Viewport) minimapArt;
    internal int GameplayMinimapMirror { get; private set; }

    internal void CaptureGameplayMinimap(int eye, (int Width, int Height) extent, ClientMain client,
        GuiDialogWorldMap dialog, float delta, bool captureMirror)
    {
        if (eye != 0) return;
        if (captureMirror)
            GameplayMinimapMirror = graphics.CaptureGameplayHudArtwork(extent, dialog, delta,
                GameGraphicsAdapter.HudCaptureKind.MinimapMirror);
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
        int image = graphics.CaptureGameplayHudArtwork(extent, dialog, delta, GameGraphicsAdapter.HudCaptureKind.Minimap,
            minimapIcons.Add);
        var viewport = map.Bounds;
        minimapArt = (image, extent, crop, dialog,
            new((float)viewport.renderX, (float)viewport.renderY,
                (float)(viewport.renderX + viewport.InnerWidth), (float)(viewport.renderY + viewport.InnerHeight)));
        CaptureMapView(dialog, map);
    }

    private HudLayer StackedMinimapFace(HudLayout layout)
    {
        var (image, _, crop, _, _) = minimapArt;
        var (panel, placement) = layout.PlaceCompanion(crop, MinimapWidth, HudStackEdge(layout, above: false),
            PanelRaise - PanelRecess, PanelRecess, above: false);
        return new(minimapFace, crop, image, panel, placement);
    }

    internal PreparedHud PrepareGameplayMinimap(HudView view, HudLayout layout, float opacity, ClientMain? client,
        VrMapHeightCapture? heights, Func<int, int, ushort[]?>? fixture, bool legacyFixture)
    {
        var (image, extent, crop, dialog, viewport) = minimapArt;
        if (image == 0 || dialog == null)
        {
            // Stock visibility, Pause and full-map promotion cancel any previous glance.
            minimapFixtureFade = default;
            return default;
        }

        HudLayer face;
        if (legacyFixture)
        {
            var panel = new VrMenuPanelGeometry(default, (crop.Right - crop.Left, crop.Bottom - crop.Top),
                Width: MinimapWidth, CurveRadius: .85f, SurfaceOffset: PanelRaise - PanelRecess);
            face = new(minimapFace, crop, image, panel, Matrix4x4.CreateRotationY(-.52f));
            MinimapFaceForHarness = face.Panel with { Anchor = (view.Anchor.Position, Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, -.52f), view.Anchor.Heading)) };
            opacity = minimapFixtureFade.Sample(face.Hits(view.Gaze, view.GazeOrigin),
                Xr.FrameTimeSeconds, Xr.FrameDeltaSeconds ?? 0);
        }
        else
        {
            if (opacity <= 0) return default;
            face = StackedMinimapFace(layout);
        }
        if (opacity <= 0) return default;

        minimapSurfaces.Clear();
        float thickness = PanelThickness;
        if (thickness > 0)
            minimapSurfaces.Add(BuildHudSurface(face with { Surface = minimapBacking, Texture = GameplayHudBackingTexture() },
                extent, thickness, opacity));
        var surface = BuildHudSurface(face, extent, 0, opacity);
        Matrix3x2? displayToMap = null;
        var mapSize = new Vector2(viewport.Z - viewport.X, viewport.W - viewport.Y);
        if (!legacyFixture && client?.EntityPlayer is { } player && float.IsFinite(player.Pos.Yaw) &&
            mapSize.X > 1 && mapSize.Y > 1)
        {
            displayToMap = HeadingUpMinimapSampling(mapSize, player.Pos.Yaw);
            surface = surface with { MapSampling = new(
                new(viewport.X / extent.Width, 1 - viewport.W / extent.Height,
                    viewport.Z / extent.Width, 1 - viewport.Y / extent.Height), displayToMap.Value) };
        }
        if (client?.Api is ICoreClientAPI api)
            surface = WithMinimapTerrain(surface, face.Panel, dialog, viewport, crop, extent, api, heights, fixture);
        minimapSurfaces.Add(surface);
        var origin = new Vector2(crop.Left, crop.Top);
        var size = new Vector2(face.Panel.Extent.Width, face.Panel.Extent.Height);
        var min = (new Vector2(viewport.X, viewport.Y) - origin) / size;
        var max = (new Vector2(viewport.Z, viewport.W) - origin) / size;
        AddMapPins(dialog, face.Panel, surface, minimapIcons, origin, min, max, minimapSurfaces,
            displayToMap, client?.EntityPlayer?.Pos.Yaw ?? 0);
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
        minimapFixtureFade = default;
        minimapArt = default;
        minimapSurfaces.Clear();
        minimapIcons.Clear();
        ReleaseHudSurface(minimapFace);
        ReleaseHudSurface(minimapBacking);
        ReleaseMinimapTerrain();
    }
}
