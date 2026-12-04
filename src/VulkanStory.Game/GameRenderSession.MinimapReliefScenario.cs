namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private MinimapMarker[] flatMinimapEyes = [];
    private MinimapMarker[] lowMinimapEyes = [];
    private Func<int, int, ushort[]?>? raisedMinimapColumns;
    private static readonly Func<int, int, ushort[]?> MissingMinimapColumns = (_, _) => null;
    private Func<int, int, ushort[]?>? MinimapScenarioElevation =>
        MinimapHarness && workspaceStageStarted && !headlessDone ? minimapStep switch
        {
            MinimapStep.ReliefLow or MinimapStep.ReliefHigh => raisedMinimapColumns,
            MinimapStep.ReliefMissing => MissingMinimapColumns,
            _ => null
        } : null;

    private bool IsMinimapReliefStep => minimapStep is MinimapStep.ReliefFlat or MinimapStep.ReliefLow
        or MinimapStep.ReliefHigh or MinimapStep.ReliefMissing;

    private void PrepareMinimapReliefColumns(int seaLevel, int worldHeight)
    {
        var column = new ushort[VrMapHeightCache.ColumnSize];
        Array.Fill(column, (ushort)(seaLevel + (worldHeight - seaLevel) * 3 / 5));
        raisedMinimapColumns = (_, _) => column;
    }

    private bool ObserveMinimapRelief()
    {
        switch (minimapStep)
        {
            case MinimapStep.ReliefFlat:
                flatMinimapEyes = minimapEyes.ToArray();
                break;
            case MinimapStep.ReliefLow:
                if (!RequireRaisedTerrain(flatMinimapEyes, .001f, .0005f)) return false;
                lowMinimapEyes = minimapEyes.ToArray();
                break;
            case MinimapStep.ReliefHigh:
                if (!RequireRaisedTerrain(lowMinimapEyes, .003f, .002f)) return false;
                break;
            case MinimapStep.ReliefMissing:
                // Missing elevations must still show the stock pixels, at the flat face in each eye.
                Require(AtFlatFace(), $"Minimap without elevation did not match the flat stereo face: " +
                    $"flat {string.Join(", ", flatMinimapEyes)}; missing {string.Join(", ", minimapEyes)}.");
                break;
        }
        return true;

        bool AtFlatFace() => Enumerable.Range(0, 2).All(eye =>
            minimapEyes[eye].Count >= .85f * flatMinimapEyes[eye].Count &&
            Math.Abs(minimapEyes[eye].X - flatMinimapEyes[eye].X) < .003f &&
            Math.Abs(minimapEyes[eye].Y - flatMinimapEyes[eye].Y) < .003f);

        bool RequireRaisedTerrain(MinimapMarker[] reference, float disparityIncrease, float eyeMovement)
        {
            float delta = Disparity(minimapEyes) - Disparity(reference);
            bool raised = delta > disparityIncrease && Enumerable.Range(0, 2).All(eye =>
                Math.Abs(minimapEyes[eye].X - reference[eye].X) > eyeMovement);
            // Elevation samples are published by a worker; wait only for composed evidence.
            if (!raised && minimapFrames < 60) return false;
            Require(raised, $"{minimapStep}: Map Height did not raise terrain in both eyes (disparity delta {delta:F4}); " +
                $"reference {string.Join(", ", reference)}; composed {string.Join(", ", minimapEyes)}.");
            return true;
        }

        static float Disparity(MinimapMarker[] eyes) => Math.Abs(eyes[0].X - eyes[1].X);
    }
}
