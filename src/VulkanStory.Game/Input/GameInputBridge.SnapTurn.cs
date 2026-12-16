using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game.Input;

internal sealed partial class GameInputBridge
{
    private readonly Queue<float> snapTurns = new();
    private float snapSeconds;
    private bool snapConsumed;

    private void CancelSnapTurn()
    {
        snapTurns.Clear();
        snapSeconds = 0;
        snapConsumed = false;
    }

    private void DispatchSnapTurn(float? elapsed)
    {
        var turn = Actions.Turning;
        if (Frame.Owner.Context != InputContext.Gameplay || Frame.Owner.Owner is not ClientMain client ||
            !client.IsSingleplayer || !client.EntityPlayer.Alive || client.EntityPlayer.MountedOn != null ||
            !client.MainCamera.UpdateCameraPos || turn.Value is not { } stick || turn.Phase == ActionPhase.Cancelled)
        {
            CancelSnapTurn();
            return;
        }

        // The resolver releases only at radial center. A vertical push can
        // become a turn, but sweeping straight across cannot trigger twice.
        if (!turn.Active) snapConsumed = false;
        else if (!snapConsumed && MathF.Abs(stick.X) >= .6f)
        {
            snapConsumed = true;
            bool starting = snapTurns.Count == 0;
            snapTurns.Enqueue(-MathF.CopySign(MathF.PI / 4, stick.X));
            // Elapsed covers the interval before this deflection was sampled.
            if (starting) return;
        }

        const float duration = .1f;
        float remaining = elapsed.GetValueOrDefault();
        float yaw = 0;
        while (remaining > 0 && snapTurns.TryPeek(out float angle))
        {
            float step = MathF.Min(remaining, duration - snapSeconds);
            yaw += angle * (step / duration);
            remaining -= step;
            snapSeconds += step;
            if (snapSeconds < duration) break;
            snapTurns.Dequeue();
            snapSeconds = 0;
        }
        if (yaw == 0) return;

        // PlayerCamera reads mouseYaw before producing the stock view that
        // supplies both eyes' world basis. Keep physical tracking independent.
        client.mouseYaw = GameMath.Mod(client.mouseYaw + yaw, MathF.Tau);
        client.EntityPlayer.Pos.Yaw = client.mouseYaw;
        RoomScale.Turn(yaw);
    }
}
