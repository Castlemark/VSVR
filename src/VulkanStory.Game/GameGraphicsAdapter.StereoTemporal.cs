namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    private bool reserveStereoTaaSamples = true;

    internal void SelectStereoTaaEye(int eye) => stereoTaaEye = eye;

    internal void ReleaseStereoTaaSampleTargets()
    {
        if (!reserveStereoTaaSamples) return;
        reserveStereoTaaSamples = false;
        foreach (var window in stereoTaaWindows) ReleaseTaaSampleBanks(window);
        PublishCachedTaaWorkspaceReserve(RequireLifecycleDevice());
    }

    internal void ResetStereoTaaHistory()
    {
        foreach (var window in stereoTaaWindows)
        {
            window.Valid = false;
            window.Parity = 0;
        }
    }

    internal bool PrepareStereoTaa()
    {
        if (postSettings?.EffectiveTaa != true || !TaaTargetsReady || !CompiledMotionTargetsMatch ||
            leftStereoFramebuffers is not { } left) return false;
        var right = rightStereoFramebuffers ?? left;
        if (leftStereoMotion != rightStereoMotion ||
            NativePostTarget(left, TaaHistoryIndexA) == null || NativePostTarget(left, TaaHistoryIndexB) == null ||
            (xrWorkspaceCount == 1
                ? sharedRasterRightHistory.Any(target => target is null or { Disposed: true })
                : NativePostTarget(right, TaaHistoryIndexA) == null || NativePostTarget(right, TaaHistoryIndexB) == null))
            return false;
        if (OwnedProgram("taa-cache", ref taaCacheProgram, ref taaCacheFailed) <= 0 ||
            OwnedProgram("taa-resolve", ref taaResolveProgram, ref taaResolveFailed) <= 0)
        {
            TaaReadiness = "TAA sample transport or resolve shader unavailable";
            return false;
        }
        try
        {
            if (!reserveStereoTaaSamples)
            {
                reserveStereoTaaSamples = true;
                PublishCachedTaaWorkspaceReserve(RequireLifecycleDevice());
            }
            SelectStereoTaaEye(0);
            if (!EnsureTaaSampleBanks(left[0].Width, left[0].Height)) return false;
            SelectStereoTaaEye(1);
            return EnsureTaaSampleBanks(right[0].Width, right[0].Height);
        }
        catch (Exception failure)
        {
            DisableTaa("stereo sample targets: " + failure.Message);
            return false;
        }
        finally { SelectStereoTaaEye(-1); }
    }
}
