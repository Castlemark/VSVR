using System.Numerics;
using VulkanStory.Render.Vulkan.Vr;
using VulkanStory.Settings;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static bool ControllerReplayEnabled => FlightHarness || DialogButtonsHarness;
    private sealed record ReplayStep(int Frames, Func<int, XrRuntime.TrackingFrame, XrRuntime.TrackingFrame> Sample,
        Action<int> Observe);
    private ReplayStep[]? controllerReplay;
    private int replayStep, replayFrame;
    private bool replayFailed;

    private static IEnumerable<XrRuntime.TrackingFrame> ControllerSamples(uint generation, ReplayStep[] steps)
    {
        var head = new XrRuntime.TrackedPose(new Vector3(0, 1.7f, 0), Quaternion.Identity, true, true);
        var neutral = new XrRuntime.HandTracking(VrControls.Frame, default, default, 0, false, 0,
            Stick: Vector2.Zero, A: false, B: false, X: false, Y: false, Menu: false);
        long time = 1;
        foreach (var step in steps)
        for (int frame = 0; frame < step.Frames; frame++)
        {
            yield return step.Sample(frame, new(time, generation, 1, true, head, neutral, neutral, 1));
            time += 11_111_111;
        }
    }

    private void ObserveControllerReplay()
    {
        if (Temporal.CurrentClient is not { } world) return;
        if (controllerReplay == null)
        {
            if (!worldPairComposedThisFrame || frontEndPanelRetained || world.IsPaused) return;
            Require(!(FlightHarness && DialogButtonsHarness), "Choose one controller replay.");
            controllerReplay = FlightHarness ? FlightSteps(world) : DialogButtonSteps(world);
            var xr = (SimulatedXrRuntime)Device.OpenXr!;
            xr.ReplayTracking(ControllerSamples(xr.SessionGeneration, controllerReplay));
            return;
        }
        var step = controllerReplay[replayStep];
        step.Observe(replayFrame);
        if (++replayFrame < step.Frames) return;
        replayFrame = 0;
        if (++replayStep < controllerReplay.Length) return;
        controllerReplay = null;
        Require(!replayFailed, "Controller replay failed; see individual checks.");
        workspaceStage = WorkspaceScenario.Done;
        FinishDialogWorkspaceScenario(null);
    }

    private void ReplayCheck(string scenario, bool pass, object detail)
    {
        replayFailed |= !pass;
        workspaceChecks.Add(new { scenario, status = pass ? "pass" : "fail", detail });
    }
}
