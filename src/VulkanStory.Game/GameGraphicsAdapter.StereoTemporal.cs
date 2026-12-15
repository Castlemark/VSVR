namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    internal void SelectStereoTaaEye(int eye) => stereoTaaEye = eye;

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
        if (OwnedProgram("taa-resolve", ref taaResolveProgram, ref taaResolveFailed) > 0) return true;
        TaaReadiness = "stereo TAA resolve shader unavailable";
        return false;
    }
}
