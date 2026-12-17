using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly int LocomotionHz = DialogWorkspaceHarness.Enabled
        ? Environment.GetEnvironmentVariable("VULKANSTORY_LOCOMOTION_HZ") switch
        {
            null => 0, "90" => 90, "120" => 120,
            _ => throw new InvalidOperationException("Expected 90 or 120 Hz for locomotion replay.")
        } : 0;

    private sealed class LocomotionRun
    {
        internal int Frames, Queries, Misses, MaxCells;
        internal double TotalUs, MaxUs;
        internal readonly List<object> Samples = [];
        internal float StartYaw, PhysicalYaw;
        internal Vector2 BeforeLoss, BeforeEye, BeforeStick;
        internal float Drift, EyeDrift, StepRight;
        internal bool DesktopHeld, FreshPress, ReverseRelease;
        internal double StartX, StartZ, LeanTravel, StepTravel, Standing, Sneak, Crouch;
        internal bool LostFocus, BlackedOut, Recovered, Held, Released, Opposing;
    }

    private LocomotionRun? motionRun;

    private static IEnumerable<XrRuntime.TrackingFrame> MotionSamples(int hz, uint generation)
    {
        for (int i = 0; i < 16 * hz; i++)
        {
            float t = MotionTime(i, hz);
            float x = t switch
            {
                < .65f => 0, < .95f => .1f, < 1.1f => 0,
                < 1.7f => t - 1.1f, < 4.6f => .6f, < 4.8f => 1.1f,
                < 5.2f => 1.1f, < 5.6f => 1.1f + (t - 5.2f), _ => 1.5f
            };
            float y = t is >= 2.4f and < 2.9f or >= 3.35f and < 3.55f ? 1.4f : 1.7f;
            var heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, t >= 3.2f ? MathF.PI / 2 : 0);
            bool position = t is < 4.55f or >= 4.8f, orientation = t is < 4.1f or >= 4.2f;
            var head = new XrRuntime.TrackedPose(position ? new Vector3(x, y, 0) : null,
                orientation ? heading : null, position, orientation);
            var aim = new XrRuntime.TrackedPose(null, Quaternion.Identity, false, true);
            var span = Vector3.Transform(Vector3.UnitX * .25f, heading);
            var left = new XrRuntime.HandTracking(VrControls.Touch, aim, new(-span, heading, true, true), 0, null, 0,
                Stick: t is >= 5.2f and < 5.6f ? -Vector2.UnitX : Vector2.Zero);
            var right = new XrRuntime.HandTracking(VrControls.Touch, aim, new(span, heading, true, true), 0, null, 0,
                Stick: t is >= 3.7f and < 4 ? Vector2.UnitX : Vector2.Zero,
                A: false, B: t is >= 2 and < 2.7f or >= 3.25f and < 3.8f or >= 4.85f and < 5.15f or >= 5.65f and < 5.9f);
            yield return new(1 + (long)i * 1_000_000_000 / hz, generation, 1,
                t is < 5 or >= 5.1f, head, left, right, 1);
        }
    }

    private static float MotionTime(int index, int hz) =>
        index < hz * .8 ? (float)index / hz : Math.Max(.8f, (float)(index - hz * 10) / hz);

    private void ObserveLocomotionReplay()
    {
        if (!worldPairComposedThisFrame || Temporal.CurrentClient is not { } client) return;
        var xr = (SimulatedXrRuntime)Device.OpenXr!;
        var player = client.EntityPlayer;
        if (motionRun == null)
        {
            if (frontEndPanelRetained || client.IsPaused || !player.Alive) return;
            motionRun = new() { StartYaw = client.mouseYaw, StartX = player.Pos.X, StartZ = player.Pos.Z };
            xr.ReplayTracking(MotionSamples(LocomotionHz, xr.SessionGeneration));
            return;
        }
        var run = motionRun;
        int i = run.Frames++;
        Require(xr.Tracking.DisplayTime == 1 + (long)i * 1_000_000_000 / LocomotionHz,
            $"Missing or duplicate stereo locomotion sample {i}.");
        float t = MotionTime(i, LocomotionHz);
        double height = locomotionView.Height ?? throw new InvalidOperationException($"No player view at {i}.");
        var stats = Input.Input.Locomotion.Visibility;
        run.Queries += stats.Queries;
        run.Misses += stats.Misses;
        run.MaxCells = Math.Max(run.MaxCells, stats.UniqueCells);
        run.TotalUs += stats.Microseconds;
        run.MaxUs = Math.Max(run.MaxUs, stats.Microseconds);
        double dx = player.Pos.X - run.StartX, dz = player.Pos.Z - run.StartZ;
        double distance = Math.Sqrt(dx * dx + dz * dz);
        if (t < .6f) run.Standing = height;
        if (t < .95f) run.LeanTravel = Math.Max(distance, run.LeanTravel);
        if (t < 2)
        {
            run.StepTravel = distance;
            run.StepRight = (float)dx * -MathF.Cos(run.StartYaw) + (float)dz * MathF.Sin(run.StartYaw);
        }
        if (t is >= 2.2f and < 2.4f)
        {
            if (i == 122 * LocomotionHz / 10) Input.Input.ReleaseDesktopControllers();
            if (t > 2.3f) run.DesktopHeld |= player.Controls.Sneak;
            run.Sneak = height;
            run.Held |= player.Controls.Sneak && locomotionView.Border > .95f;
        }
        if (t is >= 2.7f and < 2.9f) run.Crouch = height;
        if (t is >= 3.1f and < 3.2f) run.Released |= !player.Controls.Sneak && locomotionView.Border == 0;
        if (t is >= 3.6f and < 3.7f)
        {
            run.PhysicalYaw = player.BodyYaw;
            run.ReverseRelease |= player.Controls.Sneak && Math.Abs(height - run.Sneak) < .03;
        }
        var body = new Vector2((float)dx, (float)dz);
        var eye = body + new Vector2(locomotionView.Offset.X, locomotionView.Offset.Z);
        if (t < 4.55f) (run.BeforeLoss, run.BeforeEye) = (body, eye);
        else if (t < 5.2f)
        {
            run.Drift = Math.Max(run.Drift, Vector2.Distance(body, run.BeforeLoss));
            run.EyeDrift = Math.Max(run.EyeDrift, Vector2.Distance(eye, run.BeforeEye));
            run.BeforeStick = body;
        }
        if (t is >= 5.1f and < 5.15f) Require(!player.Controls.Sneak, "XR focus restored a cancelled hold.");
        if (t is >= 5.8f and < 5.9f) run.FreshPress |= player.Controls.Sneak;
        if (!xr.Tracking.CanLook) run.BlackedOut |= locomotionView.Blackout == 1;
        if (t is >= 4.45f and < 4.55f) run.Recovered |= locomotionView.Blackout == 0;
        if (!xr.Tracking.Focused) run.LostFocus |= !Input.Input.OwnsGameplay(client) && !player.Controls.Sneak;
        if (t is >= 5.2f and < 5.6f) run.Opposing |= Input.Input.TravelAxes.X < -.9f;
        if (i % (LocomotionHz / 10) == 0)
            run.Samples.Add(new { t, dx, dz, height, player.BodyYaw, client.mouseYaw,
                player.Controls.Sneak, locomotionView.Border, locomotionView.Blackout });
        if (run.Frames != 16 * LocomotionHz) return;
        double facing = Math.IEEERemainder(run.PhysicalYaw - run.StartYaw, Math.Tau);
        var right = new Vector2(-MathF.Cos(client.mouseYaw), MathF.Sin(client.mouseYaw));
        float combined = Vector2.Dot(body - run.BeforeStick, right);
        double turn = Math.IEEERemainder(client.mouseYaw - run.StartYaw, Math.Tau);
        var detail = new { hz = LocomotionHz, frames = run.Frames, turn, run.LeanTravel, run.StepTravel,
            run.Standing, run.Sneak, run.Crouch, run.Held, run.Released, run.BlackedOut, run.Recovered,
            run.LostFocus, run.Opposing, run.Queries, run.Misses, run.MaxCells, run.MaxUs,
            run.StepRight, run.DesktopHeld, run.FreshPress, run.ReverseRelease, run.Drift, run.EyeDrift, facing, combined,
            unavailable = new[] { "thin barrier", "ladder" }, meanUs = run.TotalUs / run.Frames, run.Samples };
        bool pass = run.LeanTravel < .05 && Math.Abs(run.StepTravel - .6) < .05 && run.Held && run.Released &&
            run.DesktopHeld && run.FreshPress && run.ReverseRelease && run.Drift < .03 && run.EyeDrift < .03 &&
            facing > 1.2 && run.StepRight > .55f && combined < -.1f &&
            Math.Abs(run.Sneak - run.Standing * .8) < .03 && Math.Abs(run.Sneak - run.Crouch - .3) < .03 &&
            Math.Abs(turn + Math.PI / 4) < .01 && run.BlackedOut && run.Recovered && run.LostFocus &&
            run.Opposing && run.Queries > run.Misses && run.Misses > 0;
        workspaceChecks.Add(new { scenario = "Locomotion", status = pass ? "pass" : "fail", detail });
        Require(pass, "Locomotion thresholds failed; see the Locomotion sample trace.");
        workspaceStage = WorkspaceScenario.Done;
        FinishDialogWorkspaceScenario(null);
    }
}
