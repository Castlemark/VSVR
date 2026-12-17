using System.Numerics;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using VulkanStory.Game.Input;
using VulkanStory.Render.Vulkan.Graph;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;
using Contact = VulkanStory.Game.RoomScaleVisibility.Contact;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool OcclusionHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_OCCLUSION") == "1";
    private static readonly float[] OcclusionEdges = [.4f, .45f, .461f, .468f, .482f, .5f, .532f, .549f, .6f, .47f, .4f];
    private int occlusionStep;
    private bool occlusionFailed;
    private RoomScaleVisibility? occlusionProbe;
    private Cuboidf[] occlusionWall = [];

    private void ObserveOcclusionEye(int eye)
    {
        if (occlusionStep >= OcclusionEdges.Length || eyeClient is not { } client) return;
        float edge = OcclusionEdges[occlusionStep];
        bool penetrating = occlusionStep == 9;
        bool angled = occlusionStep is 4 or 6;
        float yaw = angled ? .12f : 0;
        float leftSlope = angled ? -.4f : -.5f;
        float rightSlope = angled ? .65f : .5f;
        occlusionProbe ??= new RoomScaleVisibility(cell => cell.X == 0 && cell.Y == 1 && cell.Z == 0 ? occlusionWall : null);
        if (eye == 0)
        {
            // Adjacent thin shapes stress batching and expose seams between boxes.
            occlusionWall = angled
                ? Enumerable.Range(0, 32).Select(i => new Cuboidf(edge - (32 - i) * .003f, 0, .949f,
                    edge - (31 - i) * .003f, 1, .95f)).ToArray()
                : [new(0, 0, .949f, edge, 1, penetrating ? 1.001f : .95f)];
            var lens = new OpenXrEyeView(default, Quaternion.Identity, MathF.Atan(leftSlope), MathF.Atan(rightSlope), .5f, -.5f);
            var clip = RoomScaleVisibility.ClipVolume.From(lens, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), .1f);
            occlusionProbe.Observe(client.BlockAccessor, client.EntityPlayer.Pos, 1, new Vec3d(.5, 0, 1.3),
                .5, 1.7, 1, new Vector3(.032f, 0, 0), clip, clip);
        }
        Device.ClearNativeColor(PassDeclaration.DefaultFramebuffer, 0, 1, 1, 1, 1);
        Device.ShadeWorldEye(eye, 0, 0, occlusionProbe.Mask(eye));
        var image = ReadGameplayHotbarEye(eye);
        // Project the actual wall silhouette independently of the renderer's ray tests.
        double dx = edge - (eye == 0 ? .468 : .532);
        double slope = Math.Tan(Math.Atan2(dx, dx > 0 ? .05 : .051) + yaw);
        double expected = Math.Clamp((slope - leftSlope) / (rightSlope - leftSlope), 0, 1);
        if (penetrating && eye == 0) expected = 1;
        int mismatch = 0, black = 0;
        for (int y = 0; y < image.Height; y += 97)
        for (int x = 0; x < image.Width; x++)
        {
            int p = (y * image.Width + x) * 4;
            bool dark = image.Bytes![p] < 4;
            if (dark) black++;
            if (Math.Abs(x + .5 - expected * image.Width) > 1 &&
                (x + .5 < expected * image.Width ? !dark : image.Bytes[p] < 251)) mismatch++;
        }
        occlusionFailed |= mismatch != 0;
        workspaceChecks.Add(new { scenario = $"Occlusion/{occlusionStep}/{eye}", expected, black, mismatch,
            status = mismatch == 0 ? "pass" : "fail" });
        if (eye == 1) occlusionStep++;
    }

    private static readonly int LocomotionHz = DialogWorkspaceHarness.Enabled
        ? Environment.GetEnvironmentVariable("VULKANSTORY_LOCOMOTION_HZ") switch
        {
            null => 0, "90" => 90, "120" => 120,
            _ => throw new InvalidOperationException("Expected 90 or 120 Hz for locomotion replay.")
        } : 0;

    private enum Motion
    {
        Stand, Lean, Centre, Step, Sneak, DesktopRelease, Both, Crouch, Rise,
        Reverse, Unwind, HeadTurn, Snap, Blind, Clear, Offset, Lost, Found,
        Hold, Unfocused, Refocus, Neutral, Fresh, Jump, Climb, Dismount, Stick, Combined
    }

    private readonly record struct Cue(Motion Phase, int Index, int Count, XrRuntime.TrackingFrame Input);
    private readonly record struct Reading(double Time, Vector2 Body, Vector2 Eye, double Y, double Height,
        float Yaw, float Facing, bool Sneak, bool Jump, float Border, float Blackout, bool Gameplay);

    private static IEnumerable<Cue> MotionScript(int hz, uint generation)
    {
        int frame = 0;
        float x = 0;
        foreach (var phase in Enum.GetValues<Motion>())
        {
            int tenths = phase switch
            {
                Motion.Lean => 100, Motion.Stand or Motion.HeadTurn => 8, Motion.Step => 10,
                Motion.Blind or Motion.Unfocused or Motion.Refocus => 1,
                Motion.Jump => 14, Motion.Stick or Motion.Combined => 9, Motion.Climb => 6,
                _ => 3
            };
            int count = tenths * hz / 10;
            float start = x;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / hz;
                x = phase switch
                {
                    Motion.Lean => .1f, Motion.Centre => 0, Motion.Step => Math.Min(t, .6f),
                    Motion.Offset => start + .15f, Motion.Found => start + .5f,
                    Motion.Climb or Motion.Combined => start + Math.Min(t, .5f),
                    _ => start
                };
                bool low = phase is Motion.Both or Motion.Crouch || phase == Motion.HeadTurn && t is >= .1f and < .3f;
                bool button = phase switch
                {
                    Motion.Sneak or Motion.DesktopRelease or Motion.Both or Motion.Hold or Motion.Unfocused
                        or Motion.Refocus or Motion.Fresh => true,
                    Motion.HeadTurn => t < .55f, Motion.Reverse => t < .07f, _ => false
                };
                bool position = phase != Motion.Lost, orientation = phase != Motion.Blind;
                var heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, phase >= Motion.HeadTurn ? MathF.PI / 2 : 0);
                var head = new XrRuntime.TrackedPose(position ? new Vector3(x, low ? 1.4f : 1.7f, 0) : null,
                    orientation ? heading : null, position, orientation);
                var aim = new XrRuntime.TrackedPose(null, Quaternion.Identity, false, true);
                var span = Vector3.Transform(Vector3.UnitX * .25f, heading);
                bool stick = phase is Motion.Stick or Motion.Combined && t < .5f;
                var left = new XrRuntime.HandTracking(VrControls.Touch, aim, new(-span, heading, true, true), 0, null, 0,
                    Stick: stick ? -Vector2.UnitX : Vector2.Zero);
                var right = new XrRuntime.HandTracking(VrControls.Touch, aim, new(span, heading, true, true), 0, null, 0,
                    Stick: phase == Motion.Snap ? Vector2.UnitX : Vector2.Zero,
                    // A short tap avoids repeating a held Jump when rendering runs slower than the sample clock.
                    A: phase == Motion.Jump && t < .05f, B: button);
                yield return new(phase, i, count, new(1 + (long)frame++ * 1_000_000_000 / hz,
                    generation, 1, phase != Motion.Unfocused, head, left, right, 1));
            }
        }
    }

    private sealed class LocomotionRun(Cue[] script)
    {
        internal readonly Cue[] Script = script;
        internal readonly Dictionary<Motion, List<Reading>> Data = [];
        internal readonly List<string> Failures = [];
        internal int Frames, Queries, Misses, MaxCells;
        internal double TotalUs, MaxUs, StartX, StartY, StartZ;
        internal float StartYaw;
    }

    private LocomotionRun? motionRun;
    private BlockPos? motionOrigin;

    // Both traversals need the same traction and room to finish without a step or collision.
    private static BlockPos MotionOrigin(ClientMain client)
    {
        var blocks = client.BlockAccessor;
        var start = client.EntityPlayer.Pos.AsBlockPos;
        for (int radius = 0; radius <= 24; radius++)
        for (int x = -radius; x <= radius; x++)
        for (int z = -radius; z <= radius; z++)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(z)) != radius) continue;
            var centre = start.AddCopy(x, 0, z);
            centre.Y = blocks.GetRainMapHeightAt(centre.X, centre.Z) + 1;
            if (Math.Abs(centre.Y - start.Y) <= 5 && Clear(centre)) return centre;
        }
        throw new InvalidOperationException("No clear level locomotion area near the player.");

        bool Clear(BlockPos centre)
        {
            for (int x = -3; x <= 3; x++)
            for (int z = -3; z <= 3; z++)
            {
                var cell = centre.AddCopy(x, -1, z);
                var floor = blocks.GetBlock(cell, BlockLayersAccess.Solid);
                if (!floor.SideSolid[BlockFacing.UP.Index] || floor.WalkSpeedMultiplier != 1) return false;
                for (int y = 0; y < 4; y++)
                {
                    cell.Up();
                    var block = blocks.GetBlock(cell, BlockLayersAccess.Solid);
                    if (blocks.GetBlock(cell, BlockLayersAccess.Fluid).BlockId != 0 ||
                        block.WalkSpeedMultiplier != 1 || block.GetCollisionBoxes(blocks, cell) is { Length: > 0 }) return false;
                }
            }
            return true;
        }
    }

    private void ObserveLocomotionReplay()
    {
        if (!worldPairComposedThisFrame || Temporal.CurrentClient is not { } client) return;
        var xr = (SimulatedXrRuntime)Device.OpenXr!;
        var player = client.EntityPlayer;
        var pos = player.Pos;
        if (motionRun == null)
        {
            if (frontEndPanelRetained || client.IsPaused || !player.Alive) return;
            if (motionOrigin == null)
            {
                motionOrigin = MotionOrigin(client);
                pos.SetPos(motionOrigin.X + .5, motionOrigin.Y, motionOrigin.Z + .5);
                pos.Motion.Set(0, 0, 0);
                return;
            }
            if (!player.OnGround) return;
            Require(Math.Abs(pos.Y - motionOrigin.Y) < .01 && Math.Abs(pos.X - motionOrigin.X - .5) < .01 &&
                Math.Abs(pos.Z - motionOrigin.Z - .5) < .01, "Locomotion start moved before replay.");
            motionRun = new(MotionScript(LocomotionHz, xr.SessionGeneration).ToArray())
                { StartYaw = client.mouseYaw, StartX = pos.X, StartY = pos.Y, StartZ = pos.Z };
            xr.ReplayTracking(motionRun.Script.Select(c => c.Input));
            return;
        }
        var run = motionRun;
        var cue = run.Script[run.Frames++];
        if (cue.Phase is Motion.Lean or Motion.Centre or Motion.Step or Motion.Stick or Motion.Combined)
            Require(player.OnGround && !player.CollidedHorizontally && Math.Abs(pos.Y - run.StartY) < .01,
                $"Obstructed locomotion replay at {cue.Phase}/{cue.Index}.");
        Require(xr.Tracking.DisplayTime == cue.Input.DisplayTime, $"Missing stereo sample {cue.Phase}/{cue.Index}.");
        var stats = Input.Input.Locomotion.Contact;
        run.Queries += stats.Queries;
        run.Misses += stats.Misses;
        run.MaxCells = Math.Max(run.MaxCells, stats.UniqueCells);
        run.TotalUs += stats.Microseconds;
        run.MaxUs = Math.Max(run.MaxUs, stats.Microseconds);
        if (cue.Index == 0)
        {
            run.Data.Add(cue.Phase, []);
            if (cue.Phase == Motion.DesktopRelease) Input.Input.ReleaseDesktopControllers();
        }
        var body = new Vector2((float)(pos.X - run.StartX), (float)(pos.Z - run.StartZ));
        var eye = new Vector2((float)(player.CameraPos.X - run.StartX), (float)(player.CameraPos.Z - run.StartZ))
            + new Vector2(locomotionView.Offset.X, locomotionView.Offset.Z);
        run.Data[cue.Phase].Add(new((run.Frames - 1d) / LocomotionHz, body, eye, pos.Y - run.StartY,
            locomotionView.Height ?? throw new InvalidOperationException($"No view during {cue.Phase}."),
            client.mouseYaw, player.BodyYaw, player.Controls.Sneak, player.Controls.Jump,
            locomotionView.Border, locomotionView.Blackout, Input.Input.OwnsGameplay(client)));
        if (cue.Index + 1 == cue.Count) CheckMotion(run, cue.Phase);
        if (run.Frames != run.Script.Length) return;
        CheckMotionFixtures(client, run);
        var detail = new { hz = LocomotionHz, frames = run.Frames, run.Queries, run.Misses, run.MaxCells, run.MaxUs,
            meanUs = run.TotalUs / run.Frames, run.Failures };
        workspaceChecks.Add(new { scenario = "Locomotion", status = run.Failures.Count == 0 ? "pass" : "fail", detail });
        Require(run.Failures.Count == 0, "Failed: " + string.Join(", ", run.Failures));
        workspaceStage = WorkspaceScenario.Done;
        FinishDialogWorkspaceScenario(null);
    }

    private void MotionResult(LocomotionRun run, string name, bool pass, object detail)
    {
        workspaceChecks.Add(new { scenario = "Locomotion/" + name, status = pass ? "pass" : "fail", detail });
        if (!pass) run.Failures.Add(name);
    }

    private void CheckMotion(LocomotionRun run, Motion phase)
    {
        var samples = run.Data[phase];
        Reading End(Motion p) => run.Data[p][^1];
        var end = samples[^1];
        var prior = phase == Motion.Stand ? samples[0] : End(phase - 1);
        double standing = End(Motion.Stand).Height;
        double turn = Math.IEEERemainder(end.Yaw - run.StartYaw, Math.Tau);
        double facing = Math.IEEERemainder(end.Facing - run.StartYaw, Math.Tau);
        double maxTravel = samples.Max(s => Vector2.Distance(s.Body, prior.Body));
        double maxEye = samples.Max(s => Vector2.Distance(s.Eye, prior.Eye));
        double minHeight = samples.Min(s => s.Height);
        double maxRise = samples.Max(s => s.Y - prior.Y);
        int takeoffs = samples.Zip(samples.Prepend(prior), (s, p) =>
            s.Y - prior.Y > .1 && p.Y - prior.Y <= .1).Count(rising => rising);
        double maxDelta = samples.Zip(samples.Prepend(prior), (s, p) => Math.Abs(s.Height - p.Height)).Max();
        double Right(Vector2 v) => Vector2.Dot(v, new(-MathF.Cos(end.Yaw), MathF.Sin(end.Yaw)));
        double travel = Right(end.Body - prior.Body);
        double contribution = phase == Motion.Combined ? travel - Right(prior.Body - End(Motion.Dismount).Body) : 0;
        double snapSeconds = samples.FindIndex(s => Math.Abs(Math.IEEERemainder(s.Yaw - run.StartYaw, Math.Tau) + Math.PI / 4) < .001) / (double)LocomotionHz;
        bool upright = !end.Sneak && end.Border == 0 && Math.Abs(end.Height - standing) < .02;
        bool pass = phase switch
        {
            Motion.Stand => upright && end.Gameplay && end.Blackout == 0,
            Motion.Lean => maxTravel < .01 && Math.Abs(maxEye - .1) < .01,
            Motion.Centre => end.Body.Length() < .01,
            Motion.Step => Math.Abs(travel - .6) < .05 && Math.Abs(maxTravel - .6) < .05,
            Motion.Sneak => end.Sneak && end.Border > .99 && Math.Abs(end.Height - standing * .8) < .02 &&
                maxDelta < .07 && samples[LocomotionHz / 16].Height is var mid && mid > end.Height && mid < standing,
            Motion.DesktopRelease => samples.All(s => s.Sneak && s.Gameplay && s.Border > .99),
            Motion.Both or Motion.Crouch => end.Sneak && Math.Abs(end.Height - End(Motion.Sneak).Height + .3) < .02,
            Motion.Rise or Motion.Unwind => upright,
            Motion.Reverse => upright && minHeight < standing - .03 && minHeight > standing * .8 && maxDelta < .07,
            Motion.HeadTurn => facing > 1.2 && Math.Abs(turn) < .01 &&
                samples.Where(s => s.Time - samples[0].Time is > .35 and < .5).All(s => s.Sneak && Math.Abs(s.Height - End(Motion.Sneak).Height) < .02),
            Motion.Snap => Math.Abs(turn + Math.PI / 4) < .01 && Math.Abs(snapSeconds - .1) <= 1.1 / LocomotionHz && maxEye < .03,
            Motion.Blind => samples.All(s => !s.Gameplay && s.Blackout == 1),
            Motion.Clear => end.Blackout == 0 && samples[LocomotionHz / 10 - 1].Blackout is > .4f and < .6f,
            Motion.Offset => Math.Abs(maxEye - .15) < .02 && maxTravel < .02,
            Motion.Lost or Motion.Found => maxTravel < .02 && maxEye < .02,
            Motion.Hold or Motion.Fresh => end.Sneak,
            Motion.Unfocused => samples.All(s => !s.Gameplay) && !end.Sneak,
            Motion.Refocus or Motion.Neutral => samples.All(s => !s.Sneak),
            Motion.Jump => samples.Any(s => s.Jump) && !end.Jump && takeoffs == 1 &&
                maxRise is > .15 and < 2.5 && Math.Abs(end.Y - prior.Y) < .05,
            Motion.Climb => maxTravel < .02 && maxEye > .45,
            Motion.Dismount => maxTravel < .02 && maxEye < .02,
            Motion.Stick => travel < -.2,
            Motion.Combined => Math.Abs(contribution - .5) < .08,
            _ => throw new InvalidOperationException(phase.ToString())
        };
        MotionResult(run, phase.ToString(), pass, new { start = samples[0].Time, end.Time, frames = samples.Count,
            maxTravel, maxEye, minHeight, maxRise, takeoffs, maxDelta, travel, contribution, turn, facing, snapSeconds,
            end.Height, end.Sneak, end.Blackout, end.Border });
    }

    private void CheckMotionFixtures(ClientMain client, LocomotionRun run)
    {
        GameInputBridge.CheckControllerBindings();
        VrControls.CheckOptionalBindings();
        MotionResult(run, "ControllerBindings", true, new { });
        RendererSettingsPanel.CheckBindingRows(client.api);
        MotionResult(run, "BindingRows", true, new { widths = new[] { 320, 960 } });
        Cuboidf[] boxes = [new(.49f, 0, 0, .51f, 1, 1)];
        var probe = new RoomScaleVisibility(cell => cell.X == 0 && cell.Y == 1 && cell.Z == 0 ? boxes : null);
        RoomScaleVisibility.Observation At(double x) => probe.Observe(client.BlockAccessor, client.EntityPlayer.Pos,
            1, new Vec3d(.25, 0, .5), x, 1.7, .5, new Vector3(.032f, 0, 0));
        bool Both(double x, Contact expected) => At(x) is var sample && sample.Left == expected && sample.Right == expected;
        bool clear = Both(.25, Contact.Clear), crossed = Both(.75, Contact.Crossed);
        bool stayed = Both(.75, Contact.Crossed), withdrew = Both(.25, Contact.Clear);
        bool inside = At(.468).Right == Contact.Inside;
        boxes = [];
        bool opened = Both(.5, Contact.Clear);
        MotionResult(run, "ThinDoor", clear && crossed && stayed && withdrew && inside && opened,
            new { clear, crossed, stayed, withdrew, inside, opened });
        boxes = [new(0, 0, 0, 1, .25f, 1)];
        var torso = At(.25);
        MotionResult(run, "Torso", torso.Torso && torso.Left == Contact.Clear && torso.Right == Contact.Clear, torso);
        boxes = [new(0, 0, 0, 1, 1, 1)];
        var lens = new OpenXrEyeView(default, Quaternion.Identity, -.8f, .8f, .8f, -.8f);
        bool Clips(double gap, float yaw)
        {
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            var clip = RoomScaleVisibility.ClipVolume.From(lens, rotation, .1f);
            var sample = probe.Observe(client.BlockAccessor, client.EntityPlayer.Pos, 1, new Vec3d(.5, 0, 1.3),
                .5, 1.7, 1 + gap, Vector3.Transform(new Vector3(.032f, 0, 0), rotation), clip, clip);
            return sample.Left == Contact.NearPlaneCandidate || sample.Right == Contact.NearPlaneCandidate;
        }
        probe.Reset();
        bool outside = !Clips(.11, 0), front = Clips(.095, 0), away = !Clips(.05, MathF.PI);
        bool oblique = Clips(.15, MathF.PI / 4);
        MotionResult(run, "NearClip", outside && front && away && oblique, new { outside, front, away, oblique });
        foreach (int width in new[] { 300, 479, 480, 720 })
        {
            var row = RendererSettingsPanel.DistanceLayout(width, width * .55 - 5);
            MotionResult(run, $"Layout{width}", row.Stack == (width < 480) && row.Label >= 160 &&
                row.Value >= 60 && row.Label + row.Value <= width, new { row.Stack, row.Label, row.Value });
        }
    }
}
