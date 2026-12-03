using System.Numerics;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private (int Left, int Right) gameplayHotbarStereo;
    internal Vintagestory.API.Common.ItemSlot? HotbarRightDrawFailureForHarness
    {
        set => graphics.HotbarRightDrawFailureForHarness = value;
    }
    internal bool HotbarDrawFailureInjected => graphics.HotbarDrawFailureInjected;

    private void BeginGameplayHotbarItems((int Width, int Height, int Left, int Top, int Right, int Bottom) crop,
        Quaternion bodyBasis)
    {
        var left = Xr.MenuEye(0).Position;
        var right = Xr.MenuEye(1).Position;
        var inverseBasis = Quaternion.Inverse(bodyBasis);
        var halfSeparation = Vector3.Transform((right - left) * .5f, inverseBasis);
        var (geometry, _) = GameplayHudGeometry(crop, new(crop.Left, crop.Top, crop.Right, crop.Bottom), -HudRecess);
        float lift = MathF.Min(DepthSettings.VrItemLiftCm * .01f, HudRadius * .05f);
        if (lift > 0) graphics.BeginHotbarItems(crop, geometry, -halfSeparation, halfSeparation, lift,
            HotbarUnsupportedSlotForHarness);
    }
}
