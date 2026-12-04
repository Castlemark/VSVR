using System.Numerics;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;
using static VulkanStory.Render.Vulkan.VulkanDevice;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    internal readonly record struct HudLayout(float Width, float Radius, float Drop, float Forward)
    {
        internal static HudLayout AtDistance(float meters) => new(.90f, .4875f, .6491f, meters);

        internal Matrix4x4 Tilt(float recess)
        {
            var center = new Vector3(0, -Drop, -Forward - recess);
            // Pitch about the visible row center, toward the neutral eye midpoint, not the live head pose.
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
    }

    private const float HudGazeMargin = .025f;
    private const uint HudBackingRgba = 0xff302a24;
    private readonly HudSurface gameplayHudFace = new();
    private readonly HudSurface gameplayHudBacking = new();
    private int gameplayHudBackingTexture;
    private readonly HudLayer[] hudLayers = new HudLayer[3];
    private readonly MenuSurface[] gameplayHudSurfaces = new MenuSurface[4];
    private int hudSurfaceCount;
    private HudFade hudFade;
    private (Vector3 Position, Quaternion Heading) hudAnchor;

    internal void BeginGameplayHudFrame()
    {
        gameplayHudArt = 0;
        gameplayHudCrop = default;
        hudSurfaceCount = 0;
        BeginGameplaySurvivalMeterFrame();
    }

    internal void PrepareGameplayHud(Quaternion bodyBasis, float delta, HudLayout? layoutOverride, bool forceVisible)
    {
        var (extent, row) = gameplayHudCrop;
        if (!row.HasArea)
        {
            hudFade = default;
            return;
        }
        var layout = layoutOverride ?? HudLayout.AtDistance(DepthSettings.VrHudDistanceCm * .01f);
        float recess = PanelRecess;
        float thickness = PanelThickness;
        var tilt = layout.Tilt(recess);
        int layers = 0;
        Add(gameplayHudFace, row, gameplayHudArt);
        Add(survivalMeters, CropHudMeter(survivalMeterBounds), gameplaySurvivalMeterArt);
        Add(stabilityGear, CropHudMeter(stabilityGearBounds), gameplayHudArt);

        var left = Xr.MenuEye(0);
        var right = Xr.MenuEye(1);
        // Rotation-only tracking keeps the eye separation but does not translate the HUD with head motion.
        hudAnchor = ((left.Position + right.Position) * .5f, bodyBasis);
        float opacity = forceVisible ? hudFade.ForceVisible() : hudFade.Advance(LookingAtHud(), delta);
        if (opacity <= 0) return;

        if (thickness > 0) Append(hudLayers[0] with { Surface = gameplayHudBacking, Texture = GameplayHudBackingTexture() }, thickness);
        for (int i = 0; i < layers; i++) Append(hudLayers[i], 0);

        void Add(HudSurface surface, PixelRect rect, int texture)
        {
            if (texture == 0 || !rect.HasArea) return;
            var (panel, placement) = layout.Place(row, rect, recess, tilt);
            hudLayers[layers++] = new(surface, rect, texture, panel, placement);
        }

        void Append(HudLayer layer, float depth) =>
            gameplayHudSurfaces[hudSurfaceCount++] = new(
                GameplayHudMesh(layer.Surface, layer.Panel, layer.Rect, extent, depth), layer.Texture, layer.Placement,
                Premultiplied: true, PanelDepth: true, Opacity: opacity);

        bool LookingAtHud()
        {
            var direction = Xr.EyeGazeDirection ??
                Vector3.Transform(-Vector3.UnitZ, Quaternion.Slerp(left.Orientation, right.Orientation, .5f));
            direction = Vector3.Transform(direction, Quaternion.Inverse(bodyBasis));
            for (int i = 0; i < layers; i++)
                if (hudLayers[i].Hits(direction)) return true;
            return false;
        }
    }

    internal bool TryDrawGameplayHudEye(int eye)
    {
        if (hudSurfaceCount == 0) return true;
        try
        {
            Device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1);
            Device.DrawMenuProjection(eye, gameplayHudSurfaces.AsSpan(0, hudSurfaceCount), null, hudAnchor);
            return true;
        }
        catch (XrCompositionException error)
        {
            return composer.Drop(Xr, "Gameplay HUD", eye, "compose hotbar", error);
        }
    }

    internal void ReleaseGameplayHud()
    {
        BeginGameplayHudFrame();
        hudFade = default;
        ReleaseHudSurface(gameplayHudFace);
        ReleaseHudSurface(gameplayHudBacking);
        if (gameplayHudBackingTexture != 0) Device.DeleteTexture(gameplayHudBackingTexture);
        gameplayHudBackingTexture = 0;
        ReleaseHudSurface(survivalMeters);
        ReleaseHudSurface(stabilityGear);
        graphics.ReleaseGameplayHudCaptures();
    }

    private int GameplayHudMesh(HudSurface surface, VrMenuPanelGeometry geometry, PixelRect rect,
        (int Width, int Height) extent, float thickness)
    {
        var key = (rect, extent, geometry.Width, geometry.CurveRadius, geometry.SurfaceOffset, thickness);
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
        GameplayHudFaceForHarness()
    {
        var row = hudLayers[0];
        return (row.Panel, row.Placement, hudAnchor);
    }

    private readonly record struct HudLayer(HudSurface Surface, PixelRect Rect, int Texture,
        VrMenuPanelGeometry Panel, Matrix4x4 Placement)
    {
        internal bool Hits(Vector3 direction)
        {
            if (!Matrix4x4.Invert(Placement, out var fromBody)) return false;
            var hitPanel = Panel with
            {
                Offset = default, ExplicitHeight = Panel.Height + HudGazeMargin, Width = Panel.Width + HudGazeMargin
            };
            return hitPanel.Hit(Vector3.Transform(Vector3.Zero, fromBody),
                Vector3.TransformNormal(direction, fromBody)) != null;
        }
    }

    private struct HudFade
    {
        private const float FadeIn = .10f, FadeOut = .15f, Hold = 2f, MaxStep = .10f;
        private float opacity, holdRemaining;

        internal float Advance(bool looking, float delta)
        {
            float elapsed = float.IsFinite(delta) ? Math.Clamp(delta, 0, MaxStep) : 0;
            if (looking)
            {
                holdRemaining = Hold;
                return opacity = Math.Min(1, opacity + elapsed / FadeIn);
            }

            float held = Math.Min(elapsed, holdRemaining);
            holdRemaining -= held;
            // A brief miss must not freeze a fade-in that has already started.
            opacity = Math.Min(1, opacity + held / FadeIn);
            return opacity = Math.Max(0, opacity - (elapsed - held) / FadeOut);
        }

        internal float ForceVisible()
        {
            holdRemaining = 0;
            return opacity = 1;
        }
    }

    private sealed class HudSurface
    {
        public int Mesh;
        public (PixelRect, (int, int), float, float, float, float) Key;
    }
}
