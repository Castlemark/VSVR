using System.Numerics;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private const float CrosshairMissDistance = 16f;
    private (int Texture, Vector3 Point, Vector2 Pixels)? gameplayCrosshair;

    internal void CaptureGameplayCrosshair(ClientMain client, int texture, float width, float height)
    {
        if (OpenXrEye != 0 || !eyeCameraApplied || !ReferenceEquals(eyeClient, client) || texture <= 0 ||
            !(services.RendererSettings.Settings.VrShowCrosshair || worldEyeObserver?.ShowCrosshair == true) ||
            VrMenuPanels.DialogTakesGameplayAim(client)) return;

        if (GameplayAimPoint(client, includeMiss: true) is { } point)
            gameplayCrosshair = (texture, point, new(width, height));
    }

    private Vector3? GameplayAimPoint(ClientMain client, bool includeMiss) =>
        GameplayPointInTrackingSpace(GameplayAimWorldPoint(client, includeMiss));

    private Vector3? GameplayPointInTrackingSpace(Vec3d? worldPoint)
    {
        if (worldPoint == null) return null;
        var relative = new Vector3((float)(worldPoint.X - centreEyeX), (float)(worldPoint.Y - centreEyeY),
            (float)(worldPoint.Z - centreEyeZ));
        if (!(float.IsFinite(relative.X) && float.IsFinite(relative.Y) && float.IsFinite(relative.Z))) return null;
        var xr = Device.OpenXr!;
        // Undo the same rigid transform used for the world cameras. Translation
        // is relative to the stock camera (rotation-only tracking keeps its anchor).
        var midpoint = (xr.Eye(0).Position + xr.Eye(1).Position) * .5f;
        return midpoint + Vector3.Transform(relative, Quaternion.Inverse(eyeToGameRotation));
    }

    private static Vec3d? GameplayAimWorldPoint(ClientMain client, bool includeMiss)
    {
        if (client.EntitySelection is { } entity)
            return entity.Position is { } entityOrigin && entity.HitPosition is { } entityHit
                ? entityOrigin.AddCopy(entityHit) : null;
        if (client.BlockSelection is { Position: { } block, HitPosition: { } blockHit } selection)
        {
            // Placement can shift Position to the adjacent cell while HitPosition
            // remains relative to the cell whose selection box was intersected.
            if (selection.DidOffset && selection.Face is { } face)
                return blockHit.AddCopy((double)block.X - face.Normali.X, block.InternalY - face.Normali.Y,
                    block.Z - face.Normali.Z);
            return blockHit.AddCopy((double)block.X, block.InternalY, block.Z);
        }
        if (!includeMiss || client.BlockSelection != null || client.EntityPlayer is not { } player)
            return null;

        var pos = player.Pos;
        var origin = pos.XYZ.Add(player.LocalEyePos);
        return origin.AheadCopy(CrosshairMissDistance, pos.Pitch, pos.Yaw);
    }

    private VrMenuPanels.GameplayAimVisuals GameplayAimForEye() => eyeClient is { } client
        ? new(gameplayCrosshair, gameplayAimInfo, gameplayAimHelp, client.MainCamera.ZNear, client.MainCamera.ZFar,
            GameplayHudBodyBasis)
        : default;
}
