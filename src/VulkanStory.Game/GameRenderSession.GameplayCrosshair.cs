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
            VrMenuPanels.DialogTakesGameplayAim(client)) return;

        var worldPoint = GameplayCrosshairWorldPoint(client);
        if (worldPoint == null) return;
        var relative = new Vector3((float)(worldPoint.X - centreEyeX), (float)(worldPoint.Y - centreEyeY),
            (float)(worldPoint.Z - centreEyeZ));
        if (!(float.IsFinite(relative.X) && float.IsFinite(relative.Y) && float.IsFinite(relative.Z))) return;
        var xr = Device.OpenXr!;
        // Undo the same rigid transform used for the world cameras. Translation
        // is relative to the stock camera (rotation-only tracking keeps its anchor).
        var midpoint = (xr.Eye(0).Position + xr.Eye(1).Position) * .5f;
        var trackingPoint = midpoint + Vector3.Transform(relative, Quaternion.Inverse(eyeToGameRotation));
        gameplayCrosshair = (texture, trackingPoint, new(width, height));
    }

    private static Vec3d? GameplayCrosshairWorldPoint(ClientMain client)
    {
        if (client.EntitySelection is { Position: { } entityOrigin, HitPosition: { } entityHit })
            return entityOrigin.AddCopy(entityHit);
        if (client.BlockSelection is { Position: { } block, HitPosition: { } blockHit })
            return blockHit.AddCopy((double)block.X, block.InternalY, block.Z);
        if (client.EntitySelection != null || client.BlockSelection != null || client.EntityPlayer is not { } player)
            return null;

        var pos = player.Pos;
        var origin = pos.XYZ.Add(player.LocalEyePos);
        return origin.AheadCopy(CrosshairMissDistance, pos.Pitch, pos.Yaw);
    }

    private bool TryDrawGameplayCrosshairEye(int eye)
    {
        if (gameplayCrosshair is not { } crosshair || eyeClient is not { } client) return true;
        return MenuPanels.TryDrawGameplayCrosshairEye(eye, crosshair.Texture, crosshair.Point, crosshair.Pixels,
            client.MainCamera.ZNear, client.MainCamera.ZFar);
    }
}
