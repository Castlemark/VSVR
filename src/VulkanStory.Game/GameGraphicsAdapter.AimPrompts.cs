using Vintagestory.API.Client;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private FrameBufferRef? aimInfoTarget, aimHelpTarget;

    internal int CaptureAimPromptArtwork((int Width, int Height) extent, GuiDialog dialog, float delta, bool help)
    {
        ref var target = ref (help ? ref aimHelpTarget : ref aimInfoTarget);
        return CaptureGameplayHudArtwork(extent, dialog, delta, ref target);
    }

    private void ReleaseAimPromptCaptures()
    {
        ReleaseHudTarget(ref aimInfoTarget);
        ReleaseHudTarget(ref aimHelpTarget);
    }
}
