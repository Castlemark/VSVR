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
    private const float HotbarAngle = 20 * MathF.PI / 180;
    private float HotbarWidth => DepthSettings.VrHudWidthCm * .01f;
    private Vector3 HotbarFaceCenter => new Vector3(0, -MathF.Sin(HotbarAngle), -MathF.Cos(HotbarAngle))
        * (DepthSettings.VrHudDistanceCm * .01f);
    private int gameplayHudMesh;
    private float gameplayHudMeshWidth;
    private (int Width, int Height, int Left, int Top, int Right, int Bottom) gameplayHudCrop;
    private int gameplayHudArt;
    private bool gameplayHotbarVisible;

    internal int GameplayHotbarMirror => gameplayHudArt;

    internal void BeginGameplayHudFrame()
    {
        gameplayHudArt = 0;
        gameplayHotbarStereo = default;
        gameplayHotbarVisible = false;
        BeginGameplaySurvivalMeterFrame();
    }

    internal void CaptureGameplayHotbar(int eye, (int Width, int Height) extent, ClientMain client,
        HudHotbar hotbar, float delta, Quaternion bodyBasis)
    {
        // Stock dispatch has already applied ShouldReceiveRenderEvents. Render once
        // on the stock canvas so scale, slot artwork, counts and selection stay stock.
        if (eye != 0) return;
        int previous = graphics.Stated.UiImageFramebuffer;
        var viewport = graphics.Stated.Viewport;
        var scissor = graphics.Stated.Scissor;
        bool scissorEnabled = graphics.Stated.ScissorEnabled;
        var before = GameplayHotbarCrop(extent, client, hotbar);
        try
        {
            gameplayHudArt = graphics.BeginGameplayHudCapture(extent);
            if (before is { } stereoCrop) BeginGameplayHotbarItems(stereoCrop, bodyBasis);
            hotbar.OnRenderGUI(delta);
        }
        finally
        {
            gameplayHotbarStereo = graphics.EndHotbarItems();
            graphics.SelectWorldDialogFramebuffer(previous);
            graphics.Stated.Viewport = viewport;
            graphics.Stated.Scissor = scissor;
            graphics.Stated.ScissorEnabled = scissorEnabled;
        }

        // Keep the stock capture for the desktop mirror. This gate only
        // affects the stereo projection; the frame starts with no retained HUD.
        if (PauseHidesGameplayHud(client) || GameplayHotbarCrop(extent, client, hotbar) is not { } crop) return;
        if (before != crop) gameplayHotbarStereo = default;
        var (_, _, left, top, right, bottom) = crop;
        LocateGameplayStabilityGear(hotbar.Composers["hotbar"]!, extent.Width, top);
        gameplayHotbarVisible = true;
        if (gameplayHudMesh != 0 && gameplayHudCrop == crop && gameplayHudMeshWidth == HotbarWidth) return;
        if (gameplayHudMesh != 0) Device.DeleteMesh(gameplayHudMesh);
        gameplayHudMesh = 0;
        float halfWidth = HotbarWidth / 2;
        float halfHeight = halfWidth * (bottom - top) / (right - left);
        float u0 = (float)left / extent.Width, u1 = (float)right / extent.Width;
        float v0 = 1 - (float)bottom / extent.Height, v1 = 1 - (float)top / extent.Height;
        gameplayHudMesh = Device.CreateMesh(new MeshUploadData
        {
            VerticesCount = 4, IndicesCount = 6,
            xyz = [-halfWidth, -halfHeight, 0, halfWidth, -halfHeight, 0,
                   -halfWidth, halfHeight, 0, halfWidth, halfHeight, 0],
            Uv = [u0, v0, u1, v0, u0, v1, u1, v1],
            Rgba = Enumerable.Repeat(byte.MaxValue, 16).ToArray(),
            Indices = [0, 1, 2, 1, 3, 2]
        }, staticDraw: true);
        gameplayHudCrop = crop;
        gameplayHudMeshWidth = HotbarWidth;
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
        if (!gameplayHotbarVisible || gameplayHudMesh == 0) return true;
        try
        {
            // Match the world's rotation-only tracking: view origins keep stereo
            // separation, but the pair midpoint does not translate the HUD.
            Vector3 origin = (Xr.MenuEye(0).Position + Xr.MenuEye(1).Position) * .5f;
            var placement = Matrix4x4.CreateTranslation(HotbarFaceCenter);
            Device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1);
            Device.DrawMenuProjection(eye, GameplayHudSurfaces(placement), null, (origin, bodyBasis));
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
        if (gameplayHudMesh != 0) Device.DeleteMesh(gameplayHudMesh);
        gameplayHudMesh = 0;
        graphics.ReleaseGameplayHudCapture();
        ReleaseGameplaySurvivalMeters();
    }
}
