using System.Diagnostics;
using System.IO;
using System.Runtime;
using VulkanStory.Render.Vulkan.Vr;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private const int OpenXrMeasurementSeconds = 60;
    private readonly int openXrWarmupSeconds =
        Environment.GetEnvironmentVariable("VULKANSTORY_OPENXR_LONG_WARMUP") == "1" ? 30 : 10;
    private bool timedOpenXrValidation = XrRuntime.TimedValidationRequested;
    private long? timedOpenXrWorldStart;
    private bool timedOpenXrSampleStarted;
    private int timedOpenXrSubmissions;
    private int timedOpenXrMirrorBypasses;
    private readonly (XrFramePacing.Frame Frame, long Observed, bool Submitted)[]? pacingRows =
        string.IsNullOrEmpty(XrFramePacing.OutputPath) ? null : new (XrFramePacing.Frame, long, bool)[16384];
    private int pacingRowCount, pacingRowsDropped;
    private long previousProfileSubmission;
    private long profileWaitTicks, profileDispatchTicks;
    private long profileTerrainWallTicks;
    private GameGraphicsAdapter.StereoWork stereoWork;
    private readonly List<long> pairTimes = new();
    private int profileWaitCount, profileDispatchCount;
    private readonly XrCallTiming[]? profileXrCalls = XrRuntime.ProfileTimedRun ? new XrCallTiming[(int)XrProfileCall.Count] : null;
    private int profileSingleRefreshGaps, profileDoubleRefreshGaps, profileLongGaps;
    private readonly (long Tested, long Culled)[] profileTerrainFrame = new (long, long)[2];
    private readonly (long Tested, long Culled, long HierarchyTicks, long CopyTicks, long ConvertTicks, long ReduceTicks, int Hierarchies)[] profileTerrain =
        new (long, long, long, long, long, long, int)[2];

    private void AdvanceTimedOpenXrValidation(long dispatchTicks)
    {
        long now = Stopwatch.GetTimestamp();
        if (timedOpenXrWorldStart is not long start)
        {
            if (Device.OpenXr?.WorldSubmittedThisFrame != true) return;
            platform.Logger.Notification("VulkanStory XR validation: active GC mode: {0}.",
                GCSettings.IsServerGC ? "Server" : "Workstation");
            timedOpenXrWorldStart = now;
            platform.Logger.Notification("VulkanStory XR validation: world submitted; {0}-second warm-up started.",
                openXrWarmupSeconds);
            return;
        }

        double elapsed = Stopwatch.GetElapsedTime(start, now).TotalSeconds;
        int deadlineSeconds = openXrWarmupSeconds + OpenXrMeasurementSeconds;
        if (elapsed >= deadlineSeconds)
        {
            timedOpenXrValidation = false;
            double fps = (double)timedOpenXrSubmissions / OpenXrMeasurementSeconds;
            platform.Logger.Notification("VulkanStory XR validation: {0} successful stereo submissions in {1} seconds; average {2:F2} submission FPS.",
                timedOpenXrSubmissions, OpenXrMeasurementSeconds, fps);
            if (XrRuntime.ProfileTimedRun) ReportOpenXrProfile(start);
            if (pacingRows is not null) WriteOpenXrPacingTrace();
            platform.Logger.Notification("VulkanStory XR validation: {0}-second deadline reached; requesting normal save and exit.",
                deadlineSeconds);
            Input.RequestWindowExit();
            return;
        }

        if (elapsed < openXrWarmupSeconds) return;
        if (!timedOpenXrSampleStarted)
        {
            timedOpenXrSampleStarted = true;
            platform.Logger.Notification("VulkanStory XR validation: warm-up complete; 60-second measurement window started.");
        }
        bool submitted = Device.OpenXr?.WorldSubmittedThisFrame == true;
        if (submitted) timedOpenXrSubmissions++;
        if (Device.OpenXrDesktopMirrorBypassedThisFrame) timedOpenXrMirrorBypasses++;
        if (pacingRows is not null && Device.OpenXr is OpenXrRuntime { Pacing: { } pacing })
        {
            if (pacingRowCount < pacingRows.Length)
                pacingRows[pacingRowCount++] = (pacing.Sample, now, submitted);
            else
                pacingRowsDropped++;
        }
        if (XrRuntime.ProfileTimedRun) RecordOpenXrProfile(now, dispatchTicks, submitted);
    }

    private void WriteOpenXrPacingTrace()
    {
        try
        {
            using (var stream = new FileStream(XrFramePacing.OutputPath!, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream))
            {
                writer.WriteLine("frame,pid,qpc_frequency,observed_qpc,stereo_submitted,wait_enter_qpc,wait_exit_qpc,begin_enter_qpc,begin_exit_qpc,submit_enter_qpc,submit_exit_qpc,end_with_lock_enter_qpc,end_with_lock_exit_qpc,end_enter_qpc,end_exit_qpc,predicted_display_time_xr,predicted_display_period_ns,render_timeline_value,mode,active_hz,left_input,right_input,valve_result,dropped_rows");
                int pid = Environment.ProcessId;
                long frequency = Stopwatch.Frequency;
                for (int i = 0; i < pacingRowCount; i++)
                {
                    var (f, observed, submitted) = pacingRows![i];
                    writer.WriteLine(FormattableString.Invariant(
                        $"{i + 1},{pid},{frequency},{observed},{(submitted ? 1 : 0)},{f.WaitEnter},{f.WaitExit},{f.BeginEnter},{f.BeginExit},{f.SubmitEnter},{f.SubmitExit},{f.EndWithLockEnter},{f.EndWithLockExit},{f.EndEnter},{f.EndExit},{f.PredictedDisplayTime},{f.PredictedDisplayPeriod},{f.RenderTimelineValue},{(f.HalfRate ? "HalfRate" : "Native")},{f.ActiveHz},{f.LeftInput},{f.RightInput},{f.ValveResult},{pacingRowsDropped}"));
                }
            }
            platform.Logger.Notification("[DEBUG-a4f2] XR pacing trace: wrote {0} rows; dropped {1}.",
                pacingRowCount, pacingRowsDropped);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            platform.Logger.Notification("[DEBUG-a4f2] XR pacing trace write failed: {0}", error.Message);
        }
    }

    private void RecordOpenXrProfile(long now, long dispatchTicks, bool submitted)
    {
        profileDispatchTicks += dispatchTicks;
        profileDispatchCount++;
        if (Device.OpenXr?.WaitFrameTicks is long waitTicks)
        {
            profileWaitTicks += waitTicks;
            profileWaitCount++;
        }
        if (Device.OpenXr is { } xr && profileXrCalls is { } totals)
        {
            var timings = xr.CallTimings;
            for (int i = 0; i < timings.Length; i++)
            {
                var timing = timings[i];
                totals[i].Accumulate(timing.Calls, timing.TotalTicks, timing.MaxTicks);
            }
        }
        if (!submitted) return;
        AccumulateStereoWork(dispatchTicks);
        profileTerrainWallTicks += Device.StereoOcclusionCollectWallTicks;
        for (int eye = 0; eye < profileTerrain.Length; eye++)
        {
            ref var terrain = ref profileTerrain[eye];
            terrain.Tested += profileTerrainFrame[eye].Tested;
            terrain.Culled += profileTerrainFrame[eye].Culled;
            if (Device.StereoOcclusionCollectTiming(eye) is { } timing)
            {
                terrain.HierarchyTicks += timing.Total;
                terrain.CopyTicks += timing.Copy;
                terrain.ConvertTicks += timing.Convert;
                terrain.ReduceTicks += timing.Reduce;
                terrain.Hierarchies++;
            }
        }
        if (previousProfileSubmission != 0)
        {
            double gapMs = Stopwatch.GetElapsedTime(previousProfileSubmission, now).TotalMilliseconds;
            if (gapMs < 1000.0 / 90 * 1.5) profileSingleRefreshGaps++;
            else if (gapMs < 1000.0 / 90 * 2.5) profileDoubleRefreshGaps++;
            else profileLongGaps++;
        }
        previousProfileSubmission = now;
    }

    private void AccumulateStereoWork(long ticks)
    {
        pairTimes.Add(ticks);
        ref var work = ref Graphics.PairWork;
        stereoWork.CullTicks += work.CullTicks;
        stereoWork.EntityTicks += work.EntityTicks;
        stereoWork.DepthBatches += work.DepthBatches;
        stereoWork.TerrainBatches += work.TerrainBatches;
        stereoWork.ResolvedLayers += work.ResolvedLayers;
        stereoWork.TerrainReplays += work.TerrainReplays;
        stereoWork.EntityDraws += work.EntityDraws;
        stereoWork.MatchedEntities += work.MatchedEntities;
        stereoWork.EntityReplays += work.EntityReplays;
        stereoWork.OitPools += work.OitPools;
        stereoWork.AfterOitPools += work.AfterOitPools;
        stereoWork.MotionPools += work.MotionPools;
        stereoWork.Parts += work.Parts;
        stereoWork.Commands += work.Commands;
        stereoWork.LumaBypasses += work.LumaBypasses;
        stereoWork.FxaaPasses += work.FxaaPasses;
        stereoWork.ShadowPools += work.ShadowPools;
        stereoWork.OrderedBodies += work.OrderedBodies;
        stereoWork.ChangedBodies += work.ChangedBodies;
        stereoWork.MissingBodies += work.MissingBodies;
        stereoWork.EmptySchedules += work.EmptySchedules;
        stereoWork.LocalBodies += work.LocalBodies;
        stereoWork.SolidDraws += work.SolidDraws;
        stereoWork.LeftBodies += work.LeftBodies;
        stereoWork.RightBodies += work.RightBodies;
        stereoWork.Reserved += work.Reserved;
        stereoWork.Enabled += work.Enabled;
        stereoWork.ReusedCascades += work.ReusedCascades;
        stereoWork.ScheduleTicks += work.ScheduleTicks;
        stereoWork.ResolveBytes += work.ResolveBytes;
    }

    private void RecordSimulatedPair(long ticks)
    {
        AccumulateStereoWork(ticks);
        if (pairTimes.Count < 128) return;
        ReportStereoWork("simulated world pair");
        pairTimes.Clear();
        stereoWork = default;
    }

    private void ReportStereoWork(string scope)
    {
        if (pairTimes.Count == 0) return;
        pairTimes.Sort();
        double Ms(long ticks) => Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds;
        double Percentile(int p) => Ms(pairTimes[(p * pairTimes.Count - 1) / 100]);
        platform.Logger.Notification("VulkanStory XR {0}: pairs={1} p50={2:F3} p95={3:F3} p99={4:F3} ms, reused cascades={5}, terrain resolve payload bytes={6}",
            scope, pairTimes.Count, Percentile(50), Percentile(95), Percentile(99), stereoWork.ReusedCascades, stereoWork.ResolveBytes);
        platform.Logger.Notification("VulkanStory XR stock body calls: left={0} right={1} shared={2} reserved={3} enabled={4} schedule={5:F3} ms",
            stereoWork.LeftBodies, stereoWork.RightBodies, stereoWork.MatchedEntities, stereoWork.Reserved,
            stereoWork.Enabled, Ms(stereoWork.ScheduleTicks));
        platform.Logger.Notification("VulkanStory XR Multiview totals: liquid batches={0}, terrain batches={1}, terrain layer resolves={2}, replay pools={3}, terrain collection={4:F3} ms",
            stereoWork.DepthBatches, stereoWork.TerrainBatches, stereoWork.ResolvedLayers, stereoWork.TerrainReplays,
            Stopwatch.GetElapsedTime(0, stereoWork.CullTicks).TotalMilliseconds);
        platform.Logger.Notification("VulkanStory XR Multiview totals: entity draws={0}, consumed by both={1}, replay calls={2}, left preparation={3:F3} ms, mod solids={4}",
            stereoWork.EntityDraws, stereoWork.MatchedEntities, stereoWork.EntityReplays,
            Stopwatch.GetElapsedTime(0, stereoWork.EntityTicks).TotalMilliseconds, stereoWork.SolidDraws);
        platform.Logger.Notification("VulkanStory XR Multiview pools: OIT={0}, after OIT={1}, liquid motion={2}, other replay={3}, visible parts={4}, commands={5}, direct scene inputs={6}",
            stereoWork.OitPools, stereoWork.AfterOitPools, stereoWork.MotionPools,
            stereoWork.TerrainReplays - stereoWork.OitPools - stereoWork.AfterOitPools - stereoWork.MotionPools,
            stereoWork.Parts, stereoWork.Commands, stereoWork.LumaBypasses);
        platform.Logger.Notification("VulkanStory XR right body replay: ordered={0}, no match={1}, changed or sealed={2}",
            stereoWork.OrderedBodies, stereoWork.MissingBodies, stereoWork.ChangedBodies);
        platform.Logger.Notification("VulkanStory XR rendered shadow pools={0}, FXAA luma passes={1}",
            stereoWork.ShadowPools, stereoWork.FxaaPasses);
        platform.Logger.Notification("VulkanStory XR empty stock schedules={0}, eye-local body calls={1}",
            stereoWork.EmptySchedules, stereoWork.LocalBodies);
    }

    private void ReportOpenXrProfile(long start)
    {
        ReportStereoWork("submitted frame dispatch");
        long windowStart = start + openXrWarmupSeconds * Stopwatch.Frequency;
        long windowEnd = windowStart + OpenXrMeasurementSeconds * Stopwatch.Frequency;
        platform.Logger.Notification("[DEBUG-a4f2] XR profile: clock ticks [{0}, {1}); gaps at 90 Hz (<16.67 ms / <27.78 ms / longer): {2} / {3} / {4}.",
            windowStart, windowEnd, profileSingleRefreshGaps, profileDoubleRefreshGaps, profileLongGaps);
        platform.Logger.Notification("VulkanStory XR profile: {0} desktop mirror bypasses in the measurement window.",
            timedOpenXrMirrorBypasses);
        if (profileDispatchCount > 0)
            platform.Logger.Notification("[DEBUG-a4f2] XR profile: game frame dispatch mean {0:F3} ms ({1} frames; render-thread elapsed, not CPU execution).",
                Stopwatch.GetElapsedTime(0, profileDispatchTicks).TotalMilliseconds / profileDispatchCount, profileDispatchCount);
        if (profileWaitCount > 0)
            platform.Logger.Notification("[DEBUG-a4f2] XR profile: xrWaitFrame mean {0:F3} ms ({1} calls).",
                Stopwatch.GetElapsedTime(0, profileWaitTicks).TotalMilliseconds / profileWaitCount, profileWaitCount);
        if (profileXrCalls is { } totals)
            for (int i = 0; i < totals.Length; i++)
            {
                var timing = totals[i];
                if (timing.Calls == 0) continue;
                platform.Logger.Notification("[DEBUG-a4f2] XR profile: {0} mean {1:F3} ms, max {2:F3} ms ({3} calls).",
                    (XrProfileCall)i, Stopwatch.GetElapsedTime(0, timing.TotalTicks).TotalMilliseconds / timing.Calls,
                    Stopwatch.GetElapsedTime(0, timing.MaxTicks).TotalMilliseconds, timing.Calls);
            }
        platform.Logger.Notification(
            "[DEBUG-a4f2] XR terrain profile: stereo hierarchy wall time {0:F3} ms total ({1} submitted frames).",
            Stopwatch.GetElapsedTime(0, profileTerrainWallTicks).TotalMilliseconds, timedOpenXrSubmissions);
        for (int eye = 0; eye < profileTerrain.Length; eye++)
        {
            var terrain = profileTerrain[eye];
            platform.Logger.Notification(
                "[DEBUG-a4f2] XR terrain profile: {0} eye tested {1} parts, culled {2}; CPU hierarchy collect/publish {3:F3} ms total ({4} builds; {5} submitted frames).",
                eye == 0 ? "left" : "right", terrain.Tested, terrain.Culled,
                Stopwatch.GetElapsedTime(0, terrain.HierarchyTicks).TotalMilliseconds, terrain.Hierarchies, timedOpenXrSubmissions);
            platform.Logger.Notification(
                "[DEBUG-a4f2] XR terrain profile: {0} eye CPU phases (ms total): copy {1:F3}, convert {2:F3}, reduce {3:F3}.",
                eye == 0 ? "left" : "right", Stopwatch.GetElapsedTime(0, terrain.CopyTicks).TotalMilliseconds,
                Stopwatch.GetElapsedTime(0, terrain.ConvertTicks).TotalMilliseconds,
                Stopwatch.GetElapsedTime(0, terrain.ReduceTicks).TotalMilliseconds);
            foreach (var memory in Device.StereoOcclusionReadbackMemory(eye))
                platform.Logger.Notification(
                    "[DEBUG-a4f2] XR terrain profile: {0} eye readback slot {1}: {2} bytes, memory type {3}; cached coherent type compatible: {4}.",
                    eye == 0 ? "left" : "right", memory.Slot, memory.Bytes, memory.Memory, memory.CachedCoherentCompatible);
        }
    }
}
