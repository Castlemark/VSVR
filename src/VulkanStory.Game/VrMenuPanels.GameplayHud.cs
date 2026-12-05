using System.Numerics;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Vr;
using static VulkanStory.Render.Vulkan.VulkanDevice;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    internal readonly record struct HudLayout(float Width, float Radius, float Drop, float Forward)
    {
        internal static HudLayout AtDistance(float meters) => new(.90f, .4875f, .6491f, meters);

        internal Matrix4x4 Tilt(float recess) => TiltTowardViewer(new(0, -Drop, -Forward - recess));

        private static Matrix4x4 TiltTowardViewer(Vector3 center)
        {
            float pitch = MathF.Atan2(center.Y, -center.Z);
            return Matrix4x4.CreateTranslation(-center) * Matrix4x4.CreateRotationX(pitch) *
                Matrix4x4.CreateTranslation(center);
        }

        internal (VrMenuPanelGeometry Panel, Matrix4x4 Placement) Place(PixelRect row, PixelRect rect,
            float recess, Matrix4x4 tilt)
        {
            float scale = Width / (row.Right - row.Left);
            float yaw = ((row.Left + row.Right) - (rect.Left + rect.Right)) * .5f * scale / Radius;
            var panel = new VrMenuPanelGeometry(default, (rect.Right - rect.Left, rect.Bottom - rect.Top),
                new(0, -Drop + ((row.Top + row.Bottom) - (rect.Top + rect.Bottom)) * .5f * scale, Radius - Forward),
                Width: (rect.Right - rect.Left) * scale, CurveRadius: Radius, SurfaceOffset: -recess);
            return (panel, Matrix4x4.CreateRotationY(yaw) * panel.PanelTransform * tilt);
        }

        internal (VrMenuPanelGeometry Panel, Matrix4x4 Placement) PlaceCompanion(PixelRect rect,
            float width, float edge, float surfaceOffset, float recess, bool above)
        {
            float height = width * (rect.Bottom - rect.Top) / (rect.Right - rect.Left);
            var panel = new VrMenuPanelGeometry(default, (rect.Right - rect.Left, rect.Bottom - rect.Top),
                Shape: above ? VrMenuPanelShape.Cylinder : VrMenuPanelShape.Flat,
                Width: width, CurveRadius: Radius, SurfaceOffset: surfaceOffset);
            var faceCenter = panel.ControlPoint(.5f, .5f, VrControlDepth.Flat);
            if (above)
            {
                var chatCenter = Vector3.Transform(new Vector3(0, -Drop + edge + .025f + height * .5f,
                    -Forward - recess), Tilt(recess));
                return (panel, Matrix4x4.CreateTranslation(chatCenter - faceCenter) * TiltTowardViewer(chatCenter));
            }
            // Align the far edge with the tilted row's lower edge plus the gap; map height extends toward the player.
            var center = Vector3.Transform(new Vector3(0, -Drop - edge - .025f, -Forward - recess), Tilt(recess));
            center.Z += height * .5f;
            return (panel, Matrix4x4.CreateTranslation(-faceCenter) * Matrix4x4.CreateRotationX(-MathF.PI / 2) *
                Matrix4x4.CreateTranslation(center));
        }
    }

    private const float HudGazeMargin = .025f;
    private const uint HudBackingRgba = 0xff302a24;
    private readonly HudSurface gameplayHudFace = new();
    private readonly HudSurface gameplayHudBacking = new();
    private int gameplayHudBackingTexture;
    private readonly HudLayer[] hudLayers = new HudLayer[3];
    private readonly MenuSurface[] gameplayHudSurfaces = new MenuSurface[4];
    private HudFade hudFade;
    private int hudLayerCount;
    private float hudFrameOpacity;
    private bool hudSampled;
    private (VrMenuPanelGeometry Panel, Matrix4x4 Placement, (Vector3 Position, Quaternion Heading) Anchor) hudFaceSample;

    internal readonly ref struct PreparedHud(
        ReadOnlySpan<MenuSurface> surfaces, (Vector3 Position, Quaternion Heading) anchor)
    {
        internal ReadOnlySpan<MenuSurface> Surfaces { get; } = surfaces;
        internal (Vector3 Position, Quaternion Heading) Anchor { get; } = anchor;
    }

    internal void BeginGameplayHudFrame()
    {
        minimapArt = default;
        minimapRequest = null;
        MinimapFaceForHarness = PassiveChatFaceForHarness = null;
        preparedAimPrompts = 0;
        hudLayerCount = 0;
        hudFrameOpacity = 0;
        hudSampled = false;
        minimapIcons.Clear();
        GameplayMinimapMirror = 0;
        gameplayHudArt = 0;
        gameplayHudCrop = default;
        hudFaceSample = default;
        BeginGameplaySurvivalMeterFrame();
        BeginPassiveChatFrame();
    }

    internal readonly record struct HudView((Vector3 Position, Quaternion Heading) Anchor, Vector3 Gaze, Vector3 GazeOrigin);

    internal HudView ResolveHudView(Quaternion bodyBasis)
    {
        var left = Xr.MenuEye(0);
        var right = Xr.MenuEye(1);
        var center = (left.Position + right.Position) * .5f;
        var gaze = Xr.EyeGazeDirection ??
            Vector3.Transform(-Vector3.UnitZ, Quaternion.Slerp(left.Orientation, right.Orientation, .5f));
        var fromTracking = Quaternion.Inverse(bodyBasis);
        return new((center, bodyBasis), Vector3.Transform(gaze, fromTracking),
            Vector3.Transform((Xr.EyeGazeOrigin ?? center) - center, fromTracking));
    }

    internal HudLayout ResolveHudLayout(HudLayout? layoutOverride) =>
        layoutOverride ?? HudLayout.AtDistance(DepthSettings.VrHudDistanceCm * .01f);

    private float HudStackEdge(HudLayout layout, bool above)
    {
        var row = gameplayHudCrop.Row;
        if (!row.HasArea) return .05f;
        int top = row.Top;
        if (above)
        {
            var meters = CropHudMeter(survivalMeterBounds);
            var gear = CropHudMeter(stabilityGearBounds);
            if (meters.HasArea) top = Math.Min(top, meters.Top);
            if (gear.HasArea) top = Math.Min(top, gear.Top);
        }
        return ((row.Top + row.Bottom) * .5f - (above ? top : row.Top)) *
            layout.Width / (row.Right - row.Left);
    }

    private float SampleGameplayHud(HudView view, HudLayout layout, bool forceVisible)
    {
        if (hudSampled) return hudFrameOpacity;
        hudSampled = true;
        var row = gameplayHudCrop.Row;
        if (!row.HasArea)
        {
            hudFade = default;
            return 0;
        }
        float recess = PanelRecess;
        var tilt = layout.Tilt(recess);
        var (rowPanel, rowPlacement) = layout.Place(row, row, recess, tilt);
        var rowFace = new HudLayer(gameplayHudFace, row, gameplayHudArt, rowPanel, rowPlacement);
        hudLayers[hudLayerCount++] = rowFace;
        Add(survivalMeters, CropHudMeter(survivalMeterBounds), gameplaySurvivalMeterArt);
        Add(stabilityGear, CropHudMeter(stabilityGearBounds), gameplayHudArt);

        var anchor = view.Anchor;
        hudFaceSample = (rowPanel, rowPlacement, anchor);
        return hudFrameOpacity = forceVisible ? hudFade.ForceVisible() :
            hudFade.Sample(LookingAtHud(), Xr.FrameTimeSeconds, Xr.FrameDeltaSeconds ?? 0);

        void Add(HudSurface surface, PixelRect rect, int texture)
        {
            if (texture == 0 || !rect.HasArea) return;
            var (panel, placement) = layout.Place(row, rect, recess, tilt);
            hudLayers[hudLayerCount++] = new(surface, rect, texture, panel, placement);
        }

        bool LookingAtHud()
        {
            for (int i = 0; i < hudLayerCount; i++)
                if (hudLayers[i].Hits(view.Gaze)) return true;
            return minimapArt.Dialog != null &&
                StackedMinimapFace(layout).Hits(view.Gaze, view.GazeOrigin);
        }
    }

    internal PreparedHud PrepareGameplayHud(HudView view, HudLayout layout, bool forceVisible, out float opacity)
    {
        opacity = SampleGameplayHud(view, layout, forceVisible);
        if (opacity <= 0) return default;
        var extent = gameplayHudCrop.Extent;
        int surfaceCount = BuildHudPanel(gameplayHudSurfaces, hudLayers[0], gameplayHudBacking, extent, opacity);
        for (int i = 1; i < hudLayerCount; i++)
            gameplayHudSurfaces[surfaceCount++] = BuildHudSurface(hudLayers[i], extent, 0, opacity);
        return new(gameplayHudSurfaces.AsSpan(0, surfaceCount), view.Anchor);
    }

    private static VrMenuPanelGeometry HarnessHudFace(HudLayer layer, HudView view)
    {
        Matrix4x4.Decompose(layer.Placement, out _, out var rotation, out var translation);
        return layer.Panel with { Offset = Vector3.Zero, Anchor = (
            view.Anchor.Position + Vector3.Transform(translation, view.Anchor.Heading),
            Quaternion.Concatenate(rotation, view.Anchor.Heading)) };
    }

    private MenuSurface BuildHudSurface(HudLayer layer, (int Width, int Height) extent, float thickness, float opacity) =>
        new(GameplayHudMesh(layer.Surface, layer.Panel, layer.Rect, extent, thickness), layer.Texture, layer.Placement,
            Premultiplied: true, PanelDepth: true, Opacity: opacity);

    private int BuildHudPanel(Span<MenuSurface> surfaces, HudLayer face, HudSurface backing,
        (int Width, int Height) extent, float opacity = 1)
    {
        int count = 0;
        float thickness = PanelThickness;
        if (thickness > 0)
            surfaces[count++] = BuildHudSurface(face with { Surface = backing, Texture = GameplayHudBackingTexture() },
                extent, thickness, opacity);
        surfaces[count++] = BuildHudSurface(face, extent, 0, opacity);
        return count;
    }

    internal void ReleaseGameplayHud()
    {
        BeginGameplayHudFrame();
        ReleaseGameplayMinimap();
        hudFade = default;
        ReleaseHudSurface(gameplayHudFace);
        ReleaseHudSurface(gameplayHudBacking);
        if (gameplayHudBackingTexture != 0) Device.DeleteTexture(gameplayHudBackingTexture);
        gameplayHudBackingTexture = 0;
        ReleaseHudSurface(survivalMeters);
        ReleaseHudSurface(stabilityGear);
        ReleasePassiveChat();
        ReleaseAimQuad(aimInfoQuad);
        ReleaseAimQuad(aimHelpQuad);
        graphics.ReleaseGameplayHudCaptures();
    }

    private int GameplayHudMesh(HudSurface surface, VrMenuPanelGeometry geometry, PixelRect rect,
        (int Width, int Height) extent, float thickness)
    {
        var key = (rect, extent, geometry.Shape, geometry.Width, geometry.CurveRadius, geometry.SurfaceOffset, thickness);
        if (surface.Mesh != 0 && surface.Key == key) return surface.Mesh;
        var local = geometry with { Offset = default };
        var data = thickness > 0 ? VrReliefMesh.GameplayHudBacking(local, thickness) : VrReliefMesh.GameplayHudFace(local);
        var uv = data.Uv!;
        for (int i = 0; thickness == 0 && i < uv.Length; i += 2)
        {
            uv[i] = (rect.Left + uv[i] * (rect.Right - rect.Left)) / extent.Width;
            uv[i + 1] = 1 - (rect.Bottom - uv[i + 1] * (rect.Bottom - rect.Top)) / extent.Height;
        }
        int next = Device.CreateMesh(data, staticDraw: true);
        ReleaseHudSurface(surface);
        surface.Mesh = next;
        surface.Key = key;
        return next;
    }

    private unsafe int GameplayHudBackingTexture()
    {
        if (gameplayHudBackingTexture != 0) return gameplayHudBackingTexture;
        // A backing wall must not disappear when the stock artwork crop ends in transparent pixels.
        uint color = HudBackingRgba;
        return gameplayHudBackingTexture = Device.CreateTexture2DRaw(1, 1, 0x1908, (nint)(&color), 4, false);
    }

    private void ReleaseHudSurface(HudSurface surface)
    {
        if (surface.Mesh != 0) Device.DeleteMesh(surface.Mesh);
        surface.Mesh = 0;
    }

    internal (VrMenuPanelGeometry Panel, Matrix4x4 Placement, (Vector3 Position, Quaternion Heading) Anchor)
        GameplayHudFaceForHarness() => hudFaceSample;

    private readonly record struct HudLayer(HudSurface Surface, PixelRect Rect, int Texture,
        VrMenuPanelGeometry Panel, Matrix4x4 Placement)
    {
        internal bool Hits(Vector3 direction, Vector3 origin = default)
        {
            if (!Matrix4x4.Invert(Placement, out var fromBody)) return false;
            var hitPanel = Panel with
            {
                Offset = default, ExplicitHeight = Panel.Height + HudGazeMargin, Width = Panel.Width + HudGazeMargin
            };
            return hitPanel.Hit(Vector3.Transform(origin, fromBody),
                Vector3.TransformNormal(direction, fromBody)) != null;
        }
    }

    private struct HudFade
    {
        private const float FadeIn = .10f, FadeOut = .15f, Hold = 2f;
        private double? previousSample, firstMiss;
        private float opacity, opacityAtFirstMiss;
        private bool hasHit;

        internal float Sample(bool looking, double now, float frameStep)
        {
            float elapsed = previousSample is { } previous ? (float)Math.Max(0, now - previous) : frameStep;
            previousSample = now;
            if (looking)
            {
                // A returning hit cancels the hold; it does not confirm gaze stayed away during an unsampled gap.
                float fadeStep = !hasHit || firstMiss.HasValue ? frameStep : elapsed;
                firstMiss = null;
                hasHit = true;
                return opacity = Math.Min(1, opacity + fadeStep / FadeIn);
            }

            if (!hasHit) return opacity = 0;
            if (!firstMiss.HasValue)
            {
                firstMiss = now;
                opacityAtFirstMiss = Math.Min(1, opacity + elapsed / FadeIn);
            }
            float away = (float)(now - firstMiss.Value);
            float heldOpacity = Math.Min(1, opacityAtFirstMiss + Math.Min(away, Hold) / FadeIn);
            return opacity = Math.Max(0, heldOpacity - Math.Max(0, away - Hold) / FadeOut);
        }

        internal float ForceVisible()
        {
            this = default;
            return opacity = 1;
        }
    }

    private sealed class HudSurface
    {
        public int Mesh;
        public (PixelRect, (int, int), VrMenuPanelShape, float, float, float, float) Key;
    }
}
