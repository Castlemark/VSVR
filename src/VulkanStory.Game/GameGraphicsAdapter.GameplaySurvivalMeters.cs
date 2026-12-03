using Vintagestory.API.Client;

namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private FrameBufferRef? gameplaySurvivalMeterTarget;

    internal int BeginGameplaySurvivalMeterCapture((int Width, int Height) extent)
    {
        if (!UiScopeOpen) throw new InvalidOperationException("Survival meter capture requires the stock UI target.");
        if (gameplaySurvivalMeterTarget != null &&
            (gameplaySurvivalMeterTarget.Width, gameplaySurvivalMeterTarget.Height) != extent)
            ReleaseGameplaySurvivalMeterCapture();
        gameplaySurvivalMeterTarget ??= CreateOwnedTarget(extent.Width, extent.Height, withDepth: true);
        BindWorldUiCapture(gameplaySurvivalMeterTarget);
        return gameplaySurvivalMeterTarget.ColorTextureIds[0];
    }

    internal void ReleaseGameplaySurvivalMeterCapture()
    {
        if (gameplaySurvivalMeterTarget == null) return;
        DisposeFramebufferCore(RequireLifecycleDevice(), gameplaySurvivalMeterTarget, disposeTextures: true);
        gameplaySurvivalMeterTarget = null;
    }
}
