using System.Numerics;

namespace VulkanStory.Game;

internal sealed partial class VrMenuPanels
{
    private static readonly Vector3 HotbarFaceCenter = new(0, -MathF.Sin(HotbarAngle), -MathF.Cos(HotbarAngle));
    private (int Left, int Right) gameplayHotbarStereo;

    private void BeginGameplayHotbarItems((int Width, int Height, int Left, int Top, int Right, int Bottom) crop,
        Quaternion bodyBasis)
    {
        var left = Xr.MenuEye(0).Position;
        var right = Xr.MenuEye(1).Position;
        var inverseBasis = Quaternion.Inverse(bodyBasis);
        var halfSeparation = Vector3.Transform((right - left) * .5f, inverseBasis);
        graphics.BeginHotbarItems(crop, HotbarWidth, HotbarFaceCenter, -halfSeparation, halfSeparation,
            HotbarUnsupportedSlotForHarness);
    }
}
