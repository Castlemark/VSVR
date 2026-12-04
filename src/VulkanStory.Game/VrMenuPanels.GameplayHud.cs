using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private const float HudWidth = .90f, HudCurveRadius = .4875f, HudDropMeters = .6491f;
    internal bool UseHudHarnessFraming { get; set; }
    private float HudForward => UseHudHarnessFraming ? .80f : DepthSettings.VrHudDistanceCm * .01f;
    private float HotbarWidth => UseHudHarnessFraming ? .74f : HudWidth;
    private float HudRadius => UseHudHarnessFraming ? HudForward : HudCurveRadius;
    private float HudVerticalOffset =>
        UseHudHarnessFraming ? -.80f * MathF.Tan(20f * (MathF.PI / 180)) : -HudDropMeters;
    private Matrix4x4 GameplayHudTilt
    {
        get
        {
            var center = new Vector3(0, HudVerticalOffset, -HudForward - PanelRecess);
            // Pitch about the visible row center, toward the neutral eye midpoint, not the live head pose.
            float pitch = MathF.Atan2(center.Y, -center.Z);
            return Matrix4x4.CreateTranslation(-center) * Matrix4x4.CreateRotationX(pitch) *
                Matrix4x4.CreateTranslation(center);
        }
    }
    private readonly HudSurface gameplayHudFace = new();
    private readonly HudSurface gameplayHudBacking = new();
    private int gameplayHudBackingTexture;
    private (int Width, int Height, int Left, int Top, int Right, int Bottom) gameplayHudCrop;
    private int gameplayHudArt;
    private bool gameplayHotbarVisible;
    private float gameplayHudOpacity;
    private float gameplayHudHideDelay;
    private const float HudFadeInSeconds = .10f, HudFadeOutSeconds = .15f, HudHideDelaySeconds = 2f;

    internal int GameplayHotbarMirror => gameplayHudArt;

    internal void BeginGameplayHudFrame()
    {
        gameplayHudArt = 0;
        gameplayHotbarVisible = false;
        BeginGameplaySurvivalMeterFrame();
    }

    internal void CaptureGameplayHotbar(int eye, (int Width, int Height) extent, ClientMain client,
        HudHotbar hotbar, float delta)
    {
        // Stock dispatch has already applied ShouldReceiveRenderEvents. Render once
        // on the stock canvas so scale, slot artwork, counts and selection stay stock.
        if (eye != 0) return;
        int previous = graphics.Stated.UiImageFramebuffer;
        var viewport = graphics.Stated.Viewport;
        var scissor = graphics.Stated.Scissor;
        bool scissorEnabled = graphics.Stated.ScissorEnabled;
        try
        {
            gameplayHudArt = graphics.BeginGameplayHudCapture(extent);
            hotbar.OnRenderGUI(delta);
        }
        finally
        {
            graphics.SelectWorldDialogFramebuffer(previous);
            graphics.Stated.Viewport = viewport;
            graphics.Stated.Scissor = scissor;
            graphics.Stated.ScissorEnabled = scissorEnabled;
        }

        // Keep the stock capture for the desktop mirror. This gate only
        // affects the stereo projection; the frame starts with no retained HUD.
        if (PauseHidesGameplayHud(client) || GameplayHotbarCrop(extent, client, hotbar) is not { } crop) return;
        var (_, _, _, top, _, _) = crop;
        LocateGameplayStabilityGear(hotbar.Composers["hotbar"]!, extent.Width, top);
        gameplayHotbarVisible = true;
        gameplayHudCrop = crop;
    }

    private static (int Width, int Height, int Left, int Top, int Right, int Bottom)? GameplayHotbarCrop(
        (int Width, int Height) extent, ClientMain client, HudHotbar hotbar)
    {
        if (client.player?.WorldData.CurrentGameMode == EnumGameMode.Spectator ||
            hotbar.Composers["hotbar"] is not { } artwork ||
            artwork.GetElement("hotbargrid") is not GuiElementItemSlotGridBase { SlotBounds.Length: > 0 } grid)
            return null;

        // Keep the offhand/backpack slots, but exclude tooltips and survival art.
        var bounds = artwork.Bounds;
        var slot = grid.SlotBounds[0];
        int left = Math.Clamp((int)Math.Floor(bounds.renderX), 0, extent.Width);
        int right = Math.Clamp((int)Math.Ceiling(bounds.renderX + bounds.OuterWidth), 0, extent.Width);
        int top = Math.Clamp((int)Math.Floor(slot.renderY - 3), 0, extent.Height);
        int bottom = Math.Clamp((int)Math.Ceiling(slot.renderY + slot.OuterHeight + 4), 0, extent.Height);
        return right <= left || bottom <= top ? null : (extent.Width, extent.Height, left, top, right, bottom);
    }

    internal bool TryDrawGameplayHudEye(int eye, Quaternion bodyBasis)
    {
        if (!gameplayHotbarVisible || gameplayHudOpacity <= 0) return true;
        try
        {
            // Match the world's rotation-only tracking: view origins keep stereo
            // separation, but the pair midpoint does not translate the HUD.
            Vector3 origin = (Xr.MenuEye(0).Position + Xr.MenuEye(1).Position) * .5f;
            Device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1);
            Device.DrawMenuProjection(eye, GameplayHudSurfaces(), null, (origin, bodyBasis));
            return true;
        }
        catch (XrCompositionException error)
        {
            return composer.Drop(Xr, "Gameplay HUD", eye, "compose hotbar", error);
        }
    }

    internal void UpdateGameplayHudVisibility(Quaternion bodyBasis, float delta, bool forceVisible)
    {
        if (!gameplayHotbarVisible)
        {
            gameplayHudOpacity = 0;
            gameplayHudHideDelay = 0;
            return;
        }
        if (forceVisible)
        {
            gameplayHudOpacity = 1;
            gameplayHudHideDelay = 0;
            return;
        }

        var left = Xr.MenuEye(0);
        var right = Xr.MenuEye(1);
        var direction = Xr.EyeGazeDirection ??
            Vector3.Transform(-Vector3.UnitZ, Quaternion.Slerp(left.Orientation, right.Orientation, .5f));
        direction = Vector3.Transform(direction, Quaternion.Inverse(bodyBasis));
        var row = gameplayHudCrop;
        var tilt = GameplayHudTilt;
        bool looking = Hits(new(row.Left, row.Top, row.Right, row.Bottom)) ||
            (gameplaySurvivalMeterArt != 0 && Hits(CropHudMeter(survivalMeterBounds))) ||
            Hits(CropHudMeter(stabilityGearBounds));
        float elapsed = float.IsFinite(delta) ? Math.Clamp(delta, 0, .1f) : 0;
        if (looking)
        {
            gameplayHudHideDelay = HudHideDelaySeconds;
            gameplayHudOpacity = Math.Min(1, gameplayHudOpacity + elapsed / HudFadeInSeconds);
        }
        else
        {
            float holdElapsed = Math.Min(elapsed, gameplayHudHideDelay);
            gameplayHudHideDelay -= holdElapsed;
            // A missed gaze sample during the hold must not freeze an in-progress fade-in.
            gameplayHudOpacity = Math.Min(1, gameplayHudOpacity + holdElapsed / HudFadeInSeconds);
            gameplayHudOpacity = Math.Max(0, gameplayHudOpacity - (elapsed - holdElapsed) / HudFadeOutSeconds);
        }

        bool Hits(PixelRect rect)
        {
            if (!rect.HasArea) return false;
            var (panel, yaw) = GameplayHudGeometry(row, rect, -PanelRecess);
            Matrix4x4.Invert(Matrix4x4.CreateRotationY(yaw) * panel.PanelTransform * tilt, out var fromBody);
            var origin = Vector3.Transform(Vector3.Zero, fromBody);
            var ray = Vector3.TransformNormal(direction, fromBody);
            panel = panel with { Offset = default, ExplicitHeight = panel.Height + .025f, Width = panel.Width + .025f };
            return panel.Hit(origin, ray) != null;
        }
    }

    internal void ReleaseGameplayHud()
    {
        BeginGameplayHudFrame();
        gameplayHudOpacity = 0;
        gameplayHudHideDelay = 0;
        ReleaseHudSurface(gameplayHudFace);
        ReleaseHudSurface(gameplayHudBacking);
        if (gameplayHudBackingTexture != 0) Device.DeleteTexture(gameplayHudBackingTexture);
        gameplayHudBackingTexture = 0;
        graphics.ReleaseGameplayHudCapture();
        ReleaseGameplaySurvivalMeters();
    }

    private (VrMenuPanelGeometry Geometry, float Yaw) GameplayHudGeometry((int Width, int Height, int Left, int Top, int Right, int Bottom) row,
        PixelRect rect, float depth)
    {
        float metersPerPixel = HotbarWidth / (row.Right - row.Left);
        float angle = ((rect.Left + rect.Right) - (row.Left + row.Right)) * .5f * metersPerPixel / HudRadius;
        return (new(default, (rect.Right - rect.Left, rect.Bottom - rect.Top),
            new(0, HudVerticalOffset + ((row.Top + row.Bottom) - (rect.Top + rect.Bottom)) * .5f * metersPerPixel,
                HudRadius - HudForward),
            Width: (rect.Right - rect.Left) * metersPerPixel, CurveRadius: HudRadius, SurfaceOffset: depth), -angle);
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
        uint color = 0xff302a24;
        return gameplayHudBackingTexture = Device.CreateTexture2DRaw(1, 1, 0x1908, (nint)(&color), 4, false);
    }

    private void ReleaseHudSurface(HudSurface surface)
    {
        if (surface.Mesh != 0) Device.DeleteMesh(surface.Mesh);
        surface.Mesh = 0;
    }

    internal (VrMenuPanelGeometry Panel, Matrix4x4 Placement, (Vector3 Position, Quaternion Heading) Anchor)
        GameplayHudFaceForHarness(Quaternion heading)
    {
        var crop = gameplayHudCrop;
        var (panel, _) = GameplayHudGeometry(crop, new(crop.Left, crop.Top, crop.Right, crop.Bottom), -PanelRecess);
        return (panel, panel.PanelTransform * GameplayHudTilt,
            ((Xr.MenuEye(0).Position + Xr.MenuEye(1).Position) * .5f, heading));
    }

    private sealed class HudSurface
    {
        public int Mesh;
        public (PixelRect, (int, int), float, float, float, float) Key;
    }
}
