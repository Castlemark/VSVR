using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using static VulkanStory.Render.Vulkan.VulkanDevice;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private const float MinimapDistance = .85f, MinimapWidth = .30f, MinimapRightYaw = .52f;
    private readonly HudSurface minimapFace = new(), minimapBacking = new();
    private readonly MenuSurface[] minimapSurfaces = new MenuSurface[2];
    private HudFade minimapFade;
    private (int Texture, (int Width, int Height) Extent, PixelRect Crop, GuiDialogWorldMap? Dialog,
        Vector4 Viewport) minimapArt;
    internal int GameplayMinimapMirror { get; private set; }

    internal void CaptureGameplayMinimap(int eye, (int Width, int Height) extent, ClientMain client,
        GuiDialogWorldMap dialog, float delta)
    {
        if (eye != 0) return;
        // The desktop mirror keeps the stock overlay layout and visibility.
        int image = GameplayMinimapMirror = graphics.CaptureGameplayHudArtwork(extent, dialog, delta, GameGraphicsAdapter.HudCaptureKind.Minimap);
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
        var viewport = map.Bounds;
        minimapArt = (image, extent, crop, dialog,
            new((float)viewport.renderX, (float)viewport.renderY,
                (float)(viewport.renderX + viewport.InnerWidth), (float)(viewport.renderY + viewport.InnerHeight)));
        CaptureMapView(dialog, map);
    }

    internal PreparedHud PrepareGameplayMinimap(HudView view, ClientMain? client, VrMapHeightCapture? heights,
        Func<int, int, ushort[]?>? fixture)
    {
        var (image, extent, crop, dialog, viewport) = minimapArt;
        if (image == 0 || dialog == null)
        {
            // Stock visibility, Pause and full-map promotion cancel any previous glance.
            minimapFade = default;
            return default;
        }

        var panel = new VrMenuPanelGeometry(default, (crop.Right - crop.Left, crop.Bottom - crop.Top),
            Width: MinimapWidth, CurveRadius: MinimapDistance, SurfaceOffset: PanelRaise - PanelRecess);
        var placement = Matrix4x4.CreateRotationY(-MinimapRightYaw);
        var face = new HudLayer(minimapFace, crop, image, panel, placement);
        bool looking = face.Hits(view.Gaze, view.GazeOrigin);
        float opacity = minimapFade.Sample(looking, Xr.FrameTimeSeconds, Xr.FrameDeltaSeconds ?? 0);
        if (opacity <= 0) return default;

        int count = BuildHudPanel(minimapSurfaces, face, minimapBacking, extent, opacity);
        if (client?.Api is ICoreClientAPI api)
            minimapSurfaces[count - 1] = WithMinimapTerrain(minimapSurfaces[count - 1], panel, dialog, viewport, crop, extent, api, heights, fixture);
        if (DialogWorkspaceHarness.Enabled)
            MinimapFaceForHarness = panel with { Anchor = (view.Anchor.Position, Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MinimapRightYaw), view.Anchor.Heading)) };
        return new(minimapSurfaces.AsSpan(0, count), view.Anchor);
    }

    private void ReleaseGameplayMinimap()
    {
        minimapFade = default;
        minimapArt = default;
        ReleaseHudSurface(minimapFace);
        ReleaseHudSurface(minimapBacking);
        ReleaseMinimapTerrain();
    }
}
