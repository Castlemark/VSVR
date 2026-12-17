using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool FlightHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_FLIGHT") == "1";
    private const int FlightFrames = 90;
    private (double Swim, double Glide, bool Restored)? pitchResponse;

    private ReplayStep[] FlightSteps(ClientMain world)
    {
        Require(world.AllowFreemove && world.player.WorldData.CurrentGameMode == EnumGameMode.Creative,
            "Flight replay requires Creative mode with flight permitted.");
        bool initial = world.player.WorldData.FreeMove;
        List<ReplayStep> steps = [Jump("Single", initial, false)];
        if (!initial) steps.Add(Jump("Toggle", true));
        steps.Add(Travel("Forward", 1));
        steps.Add(Travel("Backward", -1));
        steps.Add(Travel("Up", 1, MathF.PI / 6));
        steps.Add(Travel("Down", 1, -MathF.PI / 6));
        if (initial) steps.Add(Jump("Toggle", false));
        steps.Add(Jump("Restore", initial));
        return [.. steps];

        ReplayStep Jump(string name, bool expected, bool paired = true) => new(FlightFrames,
            (frame, input) => input with
            {
                Right = input.Right with { A = frame is >= 12 and < 16 || paired && frame is >= 19 and < 23 }
            }, frame =>
            {
                if (frame != FlightFrames - 1) return;
                bool flying = world.player.WorldData.FreeMove;
                ReplayCheck($"Flight/{name}", flying == expected, new { flying, expected });
            });

        ReplayStep Travel(string name, float stick, float pitch = 0)
        {
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch);
            (double X, double Y, double Z) start = default;
            double altitudeDrift = 0;
            return new(FlightFrames, (frame, input) => input with
            {
                Head = input.Head with { Orientation = rotation },
                Left = input.Left with { Stick = new Vector2(0, frame is >= 12 and < 48 ? stick : 0) }
            }, frame =>
            {
                var pos = world.EntityPlayer.Pos;
                if (frame == 0)
                {
                    start = (pos.X, pos.Y, pos.Z);
                    pitchResponse = null;
                }
                double vertical = pos.Y - start.Y;
                altitudeDrift = Math.Max(altitudeDrift, Math.Abs(vertical));
                if (frame != FlightFrames - 1) return;
                // Stock yaw zero faces +Z; the sample's stick sign selects forward or reverse.
                double horizontal = stick * ((pos.X - start.X) * Math.Sin(world.mouseYaw) +
                    (pos.Z - start.Z) * Math.Cos(world.mouseYaw));
                bool flying = world.player.WorldData.FreeMove;
                int sign = Math.Sign(pitch);
                bool pass = flying && horizontal > .1 && (sign == 0 ? altitudeDrift < .02 : vertical * sign > .05);
                ReplayCheck($"Flight/{name}", pass, new { horizontal, vertical, altitudeDrift, pitch, flying });
                if (sign == 0) return;
                var response = pitchResponse.GetValueOrDefault();
                ReplayCheck($"Flight/Swim{name}", response.Swim * sign > 0, new { response.Swim });
                ReplayCheck($"Flight/Glide{name}", response.Glide * sign > .0001 && response.Restored,
                    new { response.Glide, response.Restored });
            });
        }
    }

    // Use the real in-eye hooks but detached positions and controls. Swimming consumes
    // the same FlyVector as flight; no movement flags means no stock swim sound/push.
    private void ObservePitchConsumers()
    {
        if (controllerReplay == null || replayFrame != 32 || Temporal.CurrentClient is not { } world ||
            !Input.Input.Actions.Movement.Active || !Input.Input.OwnsGameplay(world)) return;
        var player = world.EntityPlayer;
        var swim = player.Pos.Copy();
        swim.Motion.Set(0, 0, 0);
        var controls = new EntityControls();
        controls.FlyVector.Set(player.Controls.FlyVector);
        new PModulePlayerInLiquid(player).HandleSwimming(1f / 60, player, swim, controls);

        // The glide hook checks the local entity, but scopes pitch to the supplied position.
        // Start opposite the expected lift so a missing hook fails in either direction.
        float original = swim.Motion.Y > 0 ? MathF.PI + .3f : MathF.PI - .3f;
        var glide = new EntityPos { Pitch = original };
        var glider = new EntityControls { Gliding = true, GlideSpeed = .1f };
        new PModulePlayerInAir().ApplyFlying(1f / 60, player, glide, glider);
        pitchResponse = (swim.Motion.Y, glide.Motion.Y, glide.Pitch == original);
    }
}
