using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;
using static VulkanStory.Render.Vulkan.VulkanDevice;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private readonly HudSurface passiveChatFace = new();
    private readonly HudSurface passiveChatBacking = new();
    private readonly MenuSurface[] passiveChatSurfaces = new MenuSurface[2];
    private int passiveChatArtwork;
    private PixelRect passiveChatCrop;
    private (int Width, int Height) passiveChatExtent;
    internal int PassiveChatMirror => passiveChatArtwork;

    internal void BeginPassiveChatFrame()
    {
        passiveChatArtwork = 0;
        passiveChatCrop = default;
    }

    internal void CapturePassiveChat(int eye, (int Width, int Height) extent, ClientMain client,
        HudDialogChat chat, float delta)
    {
        if (eye != 0 || !chat.IsOpened()) return;
        if (PauseHidesGameplayHud(client)) return;

        // The stock dialog paints its frame, tabs, active channel and scroll
        // state together. Capture that dispatch rather than mirroring history.
        passiveChatArtwork = graphics.CapturePassiveChatArtwork(extent, chat, delta);
        passiveChatExtent = extent;
        foreach (var (key, composer) in chat.Composers)
        {
            if (composer is not { Composed: true, Enabled: true } || (key != "chat" && !chat.IsOpened(key))) continue;
            var bounds = composer.Bounds;
            passiveChatCrop = passiveChatCrop.Combine(new(
                Math.Clamp((int)Math.Floor(bounds.renderX), 0, extent.Width),
                Math.Clamp((int)Math.Floor(bounds.renderY), 0, extent.Height),
                Math.Clamp((int)Math.Ceiling(bounds.renderX + bounds.OuterWidth), 0, extent.Width),
                Math.Clamp((int)Math.Ceiling(bounds.renderY + bounds.OuterHeight), 0, extent.Height)));
        }
    }

    internal PreparedHud PreparePassiveChat(Quaternion bodyBasis)
    {
        var rect = passiveChatCrop;
        if (passiveChatArtwork == 0 || !rect.HasArea) return default;

        const float maxWidth = .55f, maxHeight = .42f, radius = 1.20f, leftYaw = .39f;
        int pixelsWide = rect.Right - rect.Left, pixelsHigh = rect.Bottom - rect.Top;
        float width = Math.Min(maxWidth, maxHeight * pixelsWide / pixelsHigh);
        var panel = new VrMenuPanelGeometry(default, (pixelsWide, pixelsHigh), new(0, -.10f, 0),
            Width: width, CurveRadius: radius, SurfaceOffset: PanelRaise - PanelRecess);
        var placement = panel.PanelTransform * Matrix4x4.CreateRotationY(leftYaw);
        int count = 0;
        if (PanelThickness > 0) Append(passiveChatBacking, GameplayHudBackingTexture(), PanelThickness);
        Append(passiveChatFace, passiveChatArtwork, 0);

        var anchor = ((Xr.MenuEye(0).Position + Xr.MenuEye(1).Position) * .5f, bodyBasis);
        if (DialogWorkspaceHarness.Enabled)
            PassiveChatFaceForHarness = panel with { Anchor = (anchor.Item1, Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, leftYaw), bodyBasis)) };
        return new(passiveChatSurfaces.AsSpan(0, count), anchor);

        void Append(HudSurface surface, int texture, float thickness) =>
            passiveChatSurfaces[count++] = new(
                GameplayHudMesh(surface, panel, rect, passiveChatExtent, thickness), texture, placement,
                Premultiplied: true, PanelDepth: true);
    }

    internal bool TryDrawPassiveChatEye(int eye, PreparedHud chat)
    {
        if (chat.Surfaces.IsEmpty) return true;
        try
        {
            Device.ClearNativeDepth(PassDeclaration.DefaultFramebuffer, 1);
            Device.DrawMenuProjection(eye, chat.Surfaces, null, chat.Anchor);
            return true;
        }
        catch (XrCompositionException error)
        {
            return composer.Drop(Xr, "Gameplay HUD", eye, "compose passive chat", error);
        }
    }

    private void ReleasePassiveChat()
    {
        BeginPassiveChatFrame();
        ReleaseHudSurface(passiveChatFace);
        ReleaseHudSurface(passiveChatBacking);
    }
}
