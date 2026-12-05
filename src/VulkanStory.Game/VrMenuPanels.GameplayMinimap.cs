using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;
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
        int image = GameplayMinimapMirror = graphics.CaptureMinimapArtwork(extent, dialog, delta);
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

    internal PreparedHud PrepareGameplayMinimap(Quaternion bodyBasis, ClientMain? client, VrMapHeightCapture? heights,
        Func<int, int, ushort[]?>? fixture)
    {
        var (image, extent, crop, dialog, viewport) = minimapArt;
        if (image == 0 || dialog == null)
        {
            // Stock visibility, Pause and full-map promotion cancel any previous glance.
            minimapFade = default;
            return default;
        }

        if (!HasWorldPanel) PrepareMapElevation(heights);
        var panel = new VrMenuPanelGeometry(default, (crop.Right - crop.Left, crop.Bottom - crop.Top),
            Width: MinimapWidth, CurveRadius: MinimapDistance, SurfaceOffset: PanelRaise - PanelRecess);
        var placement = Matrix4x4.CreateRotationY(-MinimapRightYaw);
        var left = Xr.MenuEye(0);
        var right = Xr.MenuEye(1);
        var gaze = Xr.EyeGazeDirection ??
            Vector3.Transform(-Vector3.UnitZ, Quaternion.Slerp(left.Orientation, right.Orientation, .5f));
        var center = (left.Position + right.Position) * .5f;
        var fromTracking = Quaternion.Inverse(bodyBasis);
        var direction = Vector3.Transform(gaze, fromTracking);
        var origin = Vector3.Transform((Xr.EyeGazeOrigin ?? center) - center, fromTracking);
        bool looking = new HudLayer(minimapFace, crop, image, panel, placement).Hits(direction, origin);
        float opacity = minimapFade.Sample(looking, Xr.FrameTimeSeconds, Xr.FrameDeltaSeconds ?? 0);
        if (opacity <= 0) return default;

        int count = 0;
        if (PanelThickness > 0)
            minimapSurfaces[count++] = new(GameplayHudMesh(minimapBacking, panel, crop, extent, PanelThickness),
                GameplayHudBackingTexture(), placement, Premultiplied: true, PanelDepth: true, Opacity: opacity);
        var surface = new MenuSurface(GameplayHudMesh(minimapFace, panel, crop, extent, 0), image, placement,
            Premultiplied: true, PanelDepth: true, Opacity: opacity);
        if (client?.Api is ICoreClientAPI api)
            surface = WithMinimapTerrain(surface, panel, dialog, viewport, crop, extent, api, heights, fixture);
        minimapSurfaces[count++] = surface;
        if (DialogWorkspaceHarness.Enabled)
            MinimapFaceForHarness = panel with { Anchor = (center, Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MinimapRightYaw), bodyBasis)) };
        return new(minimapSurfaces.AsSpan(0, count), (center, bodyBasis));
    }

    internal bool TryDrawGameplayMinimapEye(int eye, PreparedHud minimap)
    {
        if (minimap.Surfaces.IsEmpty) return true;
        try
        {
            Device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1);
            Device.DrawMenuProjection(eye, minimap.Surfaces, null, minimap.Anchor);
            return true;
        }
        catch (XrCompositionException error)
        {
            return composer.Drop(Xr, "Gameplay HUD", eye, "compose minimap", error);
        }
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
