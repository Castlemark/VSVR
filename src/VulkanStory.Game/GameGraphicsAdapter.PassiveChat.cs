using Vintagestory.API.Client;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private FrameBufferRef? passiveChatTarget;

    internal int CapturePassiveChatArtwork((int Width, int Height) extent, HudDialogChat chat, float delta) =>
        CaptureGameplayHudArtwork(extent, chat, delta, ref passiveChatTarget);
}
