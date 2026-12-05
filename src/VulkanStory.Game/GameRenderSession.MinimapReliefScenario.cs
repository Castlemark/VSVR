using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using VulkanStory.Contracts;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private MinimapMarker[] flatMinimapEyes = [];
    private MinimapMarker[] lowMinimapEyes = [];
    private readonly MinimapMarker[] levelMinimapEyes = new MinimapMarker[2];
    private MinimapMarker[] flatLevelEyes = [];
    private readonly MinimapMarker[] seamMinimapEyes = new MinimapMarker[2];
    private MinimapMarker[] flatSeamEyes = [];
    private Vec3d minimapPeak = new(), minimapLevel = new();
    private Vec3d minimapSeam = new();
    private double minimapSeamWidth;
    private Func<int, int, ushort[]?>? raisedMinimapColumns;
    private Func<int, int, ushort[]?>? mixedMinimapColumns;
    private static readonly Func<int, int, ushort[]?> MissingMinimapColumns = (_, _) => null;
    private Func<int, int, ushort[]?>? MinimapScenarioElevation =>
        MinimapHarness && workspaceStageStarted && !headlessDone ? minimapStep switch
        {
            MinimapStep.ReliefLow or MinimapStep.ReliefHigh or MinimapStep.ReliefPannedHigh => raisedMinimapColumns,
            MinimapStep.ReliefMissing => MissingMinimapColumns,
            MinimapStep.ReliefMixed => mixedMinimapColumns,
            _ => null
        } : null;

    private bool IsMinimapReliefStep => minimapStep is MinimapStep.ReliefFlat or MinimapStep.ReliefLow
        or MinimapStep.ReliefHigh or MinimapStep.ReliefMissing or MinimapStep.ReliefMixed
        or MinimapStep.ReliefPannedFlat or MinimapStep.ReliefPannedHigh;

    private bool IsMinimapSeamStep =>
        minimapStep is MinimapStep.ReliefFlat or MinimapStep.ReliefHigh or MinimapStep.ReliefMixed;

    private void RecordMinimapSeamEye(TextureCaptureData image, int eye)
    {
        if (IsMinimapSeamStep && minimapScenarioFace is { } face)
            seamMinimapEyes[eye] = ScanMinimapMarker(image,
                window: HudScenarioWindow(image, eye, face, padding: .09f), fullMap: true, stride: 1);
    }

    private void PrepareMinimapReliefColumns(int seaLevel, int worldHeight)
    {
        var view = minimapMarkedElement!.CurrentBlockViewBounds;
        double width = view.X2 - view.X1, length = view.Z2 - view.Z1;
        Require(width > 0 && length > 0, "Stock minimap has no world viewport.");
        const int size = GlobalConstants.ChunkSize;
        int missingX = (int)Math.Floor((view.X1 + width * .72) / size);
        int missingZ = (int)Math.Floor((view.Z1 + length * .62) / size);
        double seamX = missingX * (double)size;
        int segments = MenuPanels.DepthSettings.VrHighResolutionMapMesh
            ? VrPanelRelief.HighResolutionMapSegments : VrPanelRelief.MapSegments;
        // The heading-up mesh no longer aligns its triangles to world axes.
        // Sample a narrow strip just inside the missing tile.
        double cell = width / segments;
        minimapSeam = new(seamX + .28 * cell, 0, (missingZ + .5) * size);
        minimapSeamWidth = .52 * cell;
        Require(seamX > view.X1 + cell && minimapSeam.X < view.X2 - cell &&
            minimapSeam.Z - .2 * size > view.Z1 && minimapSeam.Z + .2 * size < view.Z2,
            "The mixed-relief seam strip must be visible inside the viewport.");
        var peak = new Vec3d(view.X1 + width * .42, 0, view.Z1 + length * .42);
        minimapPeak = peak;
        minimapLevel = new(view.X1 + width * .72, 0, view.Z1 + length * .62);
        Require((int)Math.Floor(peak.X / size) != missingX || (int)Math.Floor(peak.Z / size) != missingZ,
            "The mixed-relief landmarks must occupy different chunks.");
        raisedMinimapColumns = (chunkX, chunkZ) =>
        {
            var column = new ushort[VrMapHeightCache.ColumnSize];
            for (int z = 0; z < size; z++)
            for (int x = 0; x < size; x++)
            {
                double dx = (chunkX * size + x + .5 - peak.X) / width;
                double dz = (chunkZ * size + z + .5 - peak.Z) / length;
                double rise = Math.Clamp((.12 - Math.Sqrt(dx * dx + dz * dz)) / .045, 0, 1);
                if (chunkX == missingX && chunkZ == missingZ) rise = 1;
                if (chunkX == missingX - 1 && chunkZ == missingZ)
                {
                    // Raise the known side at the crossing triangle; keep the ridge local.
                    double fromSeam = size - x - .5;
                    rise = Math.Max(rise, Math.Clamp((1.5 * cell - fromSeam) / (.65 * cell), 0, 1));
                }
                column[z * size + x] = (ushort)(seaLevel + (worldHeight - seaLevel) * .6 * rise);
            }
            return column;
        };
        mixedMinimapColumns = (x, z) => x == missingX && z == missingZ ? null : raisedMinimapColumns(x, z);
    }

    private void PanMinimapReliefView()
    {
        // Move only the disposable client viewport; do not move the player or edit the save.
        var view = minimapMarkedElement!.CurrentBlockViewBounds;
        view.Translate((view.X2 - view.X1) * .14, 0, (view.Z2 - view.Z1) * -.10);
    }

    private void DrawMinimapReliefMarkers(GuiElementMap map, IRenderAPI render)
    {
        var view = map.CurrentBlockViewBounds;
        Draw(minimapPeak, minimapMarkerTexture, .06f, .06f);
        Draw(minimapLevel, minimapLevelTexture, .06f, .06f);
        if (IsMinimapSeamStep)
            Draw(minimapSeam, fullMapMarkerTexture, (float)(minimapSeamWidth / (view.X2 - view.X1)),
                (float)(.4 * GlobalConstants.ChunkSize / (view.Z2 - view.Z1)));

        void Draw(Vec3d world, int texture, float u, float v)
        {
            var pixel = new Vec2f();
            map.TranslateWorldPosToViewPos(world, ref pixel);
            var bounds = map.Bounds;
            float w = (float)bounds.InnerWidth * u, h = (float)bounds.InnerHeight * v;
            render.Render2DTexture(texture, (float)bounds.renderX + pixel.X - w * .5f,
                (float)bounds.renderY + pixel.Y - h * .5f, w, h, 300);
        }
    }

    private bool ObserveMinimapRelief()
    {
        if (!IsMinimapReliefStep) return true;
        Require(levelMinimapEyes.All(eye => eye.Count > 10) && Disparity(levelMinimapEyes) > .018f,
            $"{minimapStep}: missing independent stereo evidence at the second landmark.");
        if (IsMinimapSeamStep)
            Require(seamMinimapEyes.All(eye => eye.Count > 10) && Disparity(seamMinimapEyes) > .018f,
                $"{minimapStep}: missing composed stereo evidence at the seam strip: {SeamSamples()}.");
        switch (minimapStep)
        {
            case MinimapStep.ReliefFlat:
                flatMinimapEyes = minimapEyes.ToArray();
                flatLevelEyes = levelMinimapEyes.ToArray();
                flatSeamEyes = seamMinimapEyes.ToArray();
                break;
            case MinimapStep.ReliefLow:
                if (!RequireRaisedTerrain(flatMinimapEyes, .001f, .0005f)) return false;
                lowMinimapEyes = minimapEyes.ToArray();
                break;
            case MinimapStep.ReliefHigh:
                if (!RequireRaisedTerrain(lowMinimapEyes, .003f, .002f)) return false;
                Require(Disparity(seamMinimapEyes) - Disparity(flatSeamEyes) > .004f,
                    $"Known elevation did not raise the seam strip: {SeamSamples()}.");
                break;
            case MinimapStep.ReliefMissing:
                // Missing elevations must still show the stock pixels, at the flat face in each eye.
                Require(AtFlatFace(minimapEyes, flatMinimapEyes), $"Minimap without elevation did not match the flat stereo face: " +
                    $"flat {string.Join(", ", flatMinimapEyes)}; missing {string.Join(", ", minimapEyes)}.");
                break;
            case MinimapStep.ReliefMixed:
                if (!RequireRaisedTerrain(flatMinimapEyes, .004f, .002f)) return false;
                Require(AtFlatFace(seamMinimapEyes, flatSeamEyes, .0008f),
                    $"The missing-tile edge lifted or lost ink: {SeamSamples()}.");
                break;
            case MinimapStep.ReliefPannedFlat:
                // Both fixed world features should move together. East/north on the stock
                // viewport need not map to left/down on the heading-up display.
                for (int eye = 0; eye < 2; eye++)
                {
                    var peakShift = Shift(minimapEyes[eye], flatMinimapEyes[eye]);
                    var levelShift = Shift(levelMinimapEyes[eye], flatLevelEyes[eye]);
                    Require(peakShift.LengthSquared() > .002f * .002f &&
                        levelShift.LengthSquared() > .002f * .002f &&
                        System.Numerics.Vector2.Dot(peakShift, levelShift) > 0,
                        $"Panning the map did not move both world landmarks together in eye {eye}.");
                }
                flatMinimapEyes = minimapEyes.ToArray();
                flatLevelEyes = levelMinimapEyes.ToArray();
                break;
            case MinimapStep.ReliefPannedHigh:
                if (!RequireRaisedTerrain(flatMinimapEyes, .004f, .002f)) return false;
                break;
        }
        if (minimapStep is MinimapStep.ReliefLow or MinimapStep.ReliefHigh or MinimapStep.ReliefPannedHigh)
        {
            bool raised = Disparity(levelMinimapEyes) - Disparity(flatLevelEyes) > .001f;
            if (!raised && minimapFrames < 60) return false;
            Require(raised, $"{minimapStep}: the second landmark did not rise with known elevation.");
        }
        else
            Require(AtFlatFace(levelMinimapEyes, flatLevelEyes),
                $"{minimapStep}: the missing-elevation landmark did not remain on the flat face.");
        return true;

        static System.Numerics.Vector2 Shift(MinimapMarker marker, MinimapMarker reference) =>
            new(marker.X - reference.X, marker.Y - reference.Y);

        static bool AtFlatFace(MinimapMarker[] samples, MinimapMarker[] reference, float tolerance = .003f) =>
            Enumerable.Range(0, 2).All(eye =>
            samples[eye].Count >= .85f * reference[eye].Count &&
            Math.Abs(samples[eye].X - reference[eye].X) < tolerance &&
            Math.Abs(samples[eye].Y - reference[eye].Y) < tolerance);

        string SeamSamples() => $"flat [{string.Join(", ", flatSeamEyes)}]; composed [{string.Join(", ", seamMinimapEyes)}]";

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
