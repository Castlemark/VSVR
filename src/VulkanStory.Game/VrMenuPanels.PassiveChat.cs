using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;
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
        passiveChatArtwork = graphics.CaptureGameplayHudArtwork(extent, chat, delta, GameGraphicsAdapter.HudCaptureKind.PassiveChat);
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

    internal PreparedHud PreparePassiveChat(HudView view, HudLayout layout, bool legacyFixture)
    {
        var rect = passiveChatCrop;
        if (passiveChatArtwork == 0 || !rect.HasArea) return default;

        const float maxWidth = .55f, maxHeight = .42f;
        int pixelsWide = rect.Right - rect.Left, pixelsHigh = rect.Bottom - rect.Top;
        float width = Math.Min(maxWidth, maxHeight * pixelsWide / pixelsHigh);
        float surfaceOffset = PanelRaise - PanelRecess;
        var (panel, placement) = layout.PlaceCompanion(rect, width * 1.5f, HudStackEdge(layout, above: true),
            surfaceOffset, PanelRecess, above: true);
        if (legacyFixture)
        {
            panel = new(default, (pixelsWide, pixelsHigh), new(0, -.10f, 0),
                Width: width, CurveRadius: 1.20f, SurfaceOffset: surfaceOffset);
            placement = panel.PanelTransform * Matrix4x4.CreateRotationY(.39f);
            PassiveChatFaceForHarness = panel with { Anchor = (view.Anchor.Position, Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, .39f), view.Anchor.Heading)) };
        }
        int count = BuildHudPanel(passiveChatSurfaces, new(passiveChatFace, rect, passiveChatArtwork, panel, placement),
            passiveChatBacking, passiveChatExtent);
        return new(passiveChatSurfaces.AsSpan(0, count), view.Anchor);
    }

    private void ReleasePassiveChat()
    {
        BeginPassiveChatFrame();
        ReleaseHudSurface(passiveChatFace);
        ReleaseHudSurface(passiveChatBacking);
    }
}
