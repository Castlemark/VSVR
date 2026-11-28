using System.Numerics;
using VulkanStory.Contracts;

namespace VulkanStory.Game;

internal sealed class EquipmentRasterStereo(TextureCaptureData left, TextureCaptureData right, int originX, int originY,
    VrMenuPanelGeometry support, Vector3 leftEye, Vector3 rightEye)
{
    private const int Radius = 2;
    private const float FarPercentile = .10f, NearPercentile = .90f;
    private readonly record struct MatchedPixel(int X, int Y, float Depth);
    private sealed record Matches(List<float> Low, List<float> High, int LowEligible, int HighEligible);
    internal sealed record Evidence(int LeftPixels, int RightPixels, int LowUCount, int HighUCount, int LowUEligible, int HighUEligible,
        float LowUMedian, float HighUMedian, float LowUNear, float HighUNear, float Far, float Median, float Near,
        float DepthPerPixel, bool CalibrationValid, float CalibrationError, float CalibrationCoverage,
        float CalibrationSubsetError, float[] CalibrationPhases, bool MonoControlRejected)
    {
        public float LowUMatchFraction => LowUEligible > 0 ? (float)LowUCount / LowUEligible : 0;
        public float HighUMatchFraction => HighUEligible > 0 ? (float)HighUCount / HighUEligible : 0;
    }

    internal Evidence Measure(float expectedDepth) => Measure(right, expectedDepth);

    internal Evidence MeasureUnequalControl()
    {
        var center = new Vector2((right.Width - 1) / 2f, (right.Height - 1) / 2f);
        int shift = Triangulate(center, center + Vector2.UnitX) > support.ShelfFaceDepth ? 6 : -6;
        var bytes = new byte[right.Bytes!.Length];
        for (int row = 0; row < right.Height; row++)
        {
            int rowStart = row * right.Width;
            Array.Copy(right.Bytes, 4 * (rowStart + Math.Max(0, -shift)), bytes,
                4 * (rowStart + Math.Max(0, shift)), 4 * (right.Width - Math.Abs(shift)));
        }
        return Measure(new TextureCaptureData { Width = right.Width, Height = right.Height, Bytes = bytes });
    }

    private Evidence Measure(TextureCaptureData other, float? expectedDepth = null)
    {
        int leftPixels = Count(left, out int minX, out int maxX);
        int rightPixels = Count(other, out _, out _);
        float split = (minX + maxX) / 2f;
        List<MatchedPixel>? matchedPixels = expectedDepth.HasValue ? [] : null;
        var (low, high, lowEligible, highEligible) = Sample(other, minX, maxX, split, matchedPixels);
        bool monoControlRejected = false;
        bool calibrationValid = false;
        float calibrationError = 0;
        float calibrationCoverage = 0;
        float calibrationSubsetError = 0;
        float[] phases = [];
        if (expectedDepth is { } depth)
        {
            var (monoLow, monoHigh, _, _) = Sample(left, minX, maxX, split);
            monoControlRejected = monoLow.Count >= 8 && monoHigh.Count >= 8 &&
                Math.Abs(Percentile(monoLow, .8f) - support.ShelfFaceDepth) < .001f &&
                Math.Abs(Percentile(monoHigh, .8f) - support.ShelfFaceDepth) < .001f;
            (calibrationValid, calibrationError, calibrationCoverage, calibrationSubsetError, phases) =
                Calibrate(matchedPixels!, split, low, high, depth);
        }
        float depthPerPixel = new[] { minX, (int)split, maxX }.Max(x =>
        {
            var point = new Vector2(x, (left.Height - 1) / 2f);
            var near = Triangulate(point, point + Vector2.UnitX);
            var far = Triangulate(point, point - Vector2.UnitX);
            return near.HasValue && far.HasValue ? Math.Abs(near.Value - far.Value) / 2 : float.PositiveInfinity;
        });
        var all = low.Concat(high).ToList();
        return new(leftPixels, rightPixels, low.Count, high.Count, lowEligible, highEligible, Percentile(low, .5f), Percentile(high, .5f),
            Percentile(low, NearPercentile), Percentile(high, NearPercentile),
            Percentile(all, FarPercentile), Percentile(all, .5f), Percentile(all, NearPercentile),
            float.IsFinite(depthPerPixel) ? depthPerPixel : 0, calibrationValid, calibrationError, calibrationCoverage,
            calibrationSubsetError, phases, monoControlRejected);
    }

    private (bool Valid, float Error, float Coverage, float SubsetError, float[] Phases) Calibrate(List<MatchedPixel> matchedPixels,
        float split, List<float> realLow, List<float> realHigh, float expectedDepth)
    {
        const int minimumPerHalf = 32;
        var center = new Vector2(split, (left.Height - 1) / 2f);
        if (realLow.Count < minimumPerHalf || realHigh.Count < minimumPerHalf ||
            ExpectedShift(center, expectedDepth) is not { } target || Math.Abs(target.X) < .5f)
            return (false, 0, 0, 0, []);
        var realAll = realLow.Concat(realHigh).ToList();
        float error = 0, coverage = 1, subsetError = 0;
        // Bracket the expected disparity at this item's depth and actual eye pose, not at a fixed generic shift.
        // A phase's intersection must preserve the real depth distribution, not just match the synthetic image.
        float[] phases = [target.X - .375f, target.X, target.X + .375f];
        foreach (float phase in phases)
        {
            Vector2 shift = target * (phase / target.X);
            var shifted = ResampleLeft(shift);
            List<float> low = [], high = [], expectedLow = [], expectedHigh = [], pairedRealLow = [], pairedRealHigh = [];
            foreach (var (x, y, realDepth) in matchedPixels)
            {
                if (MatchDepth(shifted, x, y) is not { } depth ||
                    Triangulate(new(x, y), new Vector2(x, y) + shift) is not { } expected) continue;
                (x < split ? low : high).Add(depth);
                (x < split ? expectedLow : expectedHigh).Add(expected);
                (x < split ? pairedRealLow : pairedRealHigh).Add(realDepth);
            }
            coverage = Math.Min(coverage, Math.Min((float)low.Count / realLow.Count, (float)high.Count / realHigh.Count));
            if (low.Count < minimumPerHalf || high.Count < minimumPerHalf)
                return (false, error + subsetError, coverage, subsetError, phases);
            var pairedRealAll = pairedRealLow.Concat(pairedRealHigh).ToList();
            var measuredAll = low.Concat(high).ToList();
            var expectedAll = expectedLow.Concat(expectedHigh).ToList();
            foreach (float percentile in new[] { FarPercentile, NearPercentile })
            {
                error = Math.Max(error, Difference(low, expectedLow, percentile));
                error = Math.Max(error, Difference(high, expectedHigh, percentile));
                error = Math.Max(error, Difference(measuredAll, expectedAll, percentile));
                subsetError = Math.Max(subsetError, Difference(realAll, pairedRealAll, percentile));
            }
        }
        return (coverage >= .5f && subsetError <= .003f, error + subsetError, coverage, subsetError, phases);

        static float Difference(List<float> a, List<float> b, float percentile) =>
            Math.Abs(Percentile(a, percentile) - Percentile(b, percentile));
    }

    private Vector2? ExpectedShift(Vector2 source, float depth)
    {
        var panel = support with { RasterHitBounds = null };
        if (panel.HitAtDepth(leftEye, Vector3.Normalize(OnShelf(source) - leftEye), depth) is not { } foreground ||
            panel.HitAtDepth(rightEye, Vector3.Normalize(foreground.Position - rightEye), support.ShelfFaceDepth) is not { } hit)
            return null;
        var match = new Vector2(hit.Uv.X * support.Extent.Width - originX - .5f,
            (1 - hit.Uv.Y) * support.Extent.Height - originY - .5f);
        return match - source;
    }

    private TextureCaptureData ResampleLeft(Vector2 shift)
    {
        int wholeX = (int)MathF.Floor(-shift.X), wholeY = (int)MathF.Floor(-shift.Y);
        float fractionX = -shift.X - wholeX, fractionY = -shift.Y - wholeY;
        int stride = 4 * left.Width;
        var bytes = new byte[left.Bytes!.Length];
        for (int y = Math.Max(0, -wholeY); y < Math.Min(left.Height, left.Height - wholeY - 1); y++)
        for (int x = Math.Max(0, -wholeX); x < Math.Min(left.Width, left.Width - wholeX - 1); x++)
        {
            int destination = 4 * (y * left.Width + x);
            int source = destination + 4 * wholeX + stride * wholeY;
            for (int channel = 0; channel < 4; channel++)
            {
                int i = source + channel;
                float bottom = float.Lerp(left.Bytes[i], left.Bytes[i + 4], fractionX);
                float top = float.Lerp(left.Bytes[i + stride], left.Bytes[i + stride + 4], fractionX);
                bytes[destination + channel] = (byte)MathF.Round(float.Lerp(bottom, top, fractionY));
            }
        }
        return new TextureCaptureData { Width = left.Width, Height = left.Height, Bytes = bytes };
    }

    private Matches Sample(TextureCaptureData other, int minX, int maxX, float split,
        List<MatchedPixel>? matchedPixels = null)
    {
        List<float> low = [], high = [];
        int lowEligible = 0, highEligible = 0;
        for (int y = Radius + 1; y < left.Height - Radius - 1; y += 2)
        for (int x = Math.Max(Radius + 1, minX); x <= Math.Min(maxX, left.Width - Radius - 2); x += 2)
        {
            if (!Textured(left, x, y)) continue;
            if (x < split) lowEligible++;
            else highEligible++;
            if (MatchDepth(other, x, y) is not { } depth) continue;
            matchedPixels?.Add(new(x, y, depth));
            (x < split ? low : high).Add(depth);
        }

        return new(low, high, lowEligible, highEligible);
    }

    private float? MatchDepth(TextureCaptureData other, int x, int y)
    {
        var source = new Vector2(x, y);
        if (FindMatch(left, other, x, y) is not { } target ||
            FindMatch(other, left, (int)MathF.Round(target.X), (int)MathF.Round(target.Y)) is not { } back ||
            Vector2.DistanceSquared(back, source) > 1.5f) return null;
        return Triangulate(source, target);
    }

    private float? Triangulate(Vector2 left, Vector2 right)
    {
        var a = Vector3.Normalize(OnShelf(left) - leftEye);
        var b = Vector3.Normalize(OnShelf(right) - rightEye);
        var delta = rightEye - leftEye;
        var normal = Vector3.Cross(a, b);
        float denom = normal.LengthSquared();
        if (denom < 1e-6f) return null;
        float t = Vector3.Dot(Vector3.Cross(delta, b), normal) / denom;
        float u = Vector3.Dot(Vector3.Cross(delta, a), normal) / denom;
        var leftHit = leftEye + t * a;
        var rightHit = rightEye + u * b;
        if (t <= 0 || u <= 0 || Vector3.DistanceSquared(leftHit, rightHit) > .0015f * .0015f) return null;
        var hit = (leftHit + rightHit) / 2 - support.Offset;
        return support.Shape == VrMenuPanelShape.Cylinder
            ? support.CurveRadius - MathF.Sqrt(hit.X * hit.X + hit.Z * hit.Z)
            : VrMenuPanelGeometry.Radius + hit.Z;
    }

    private Vector3 OnShelf(Vector2 p) => support.ControlPoint(
        (originX + p.X + .5f) / support.Extent.Width,
        1 - (originY + p.Y + .5f) / support.Extent.Height, VrControlDepth.Flat, onShelf: true) + support.Offset;

    private static Vector2? FindMatch(TextureCaptureData from, TextureCaptureData to, int x, int y)
    {
        if (x < Radius || x >= from.Width - Radius || y < Radius || y >= from.Height - Radius) return null;
        const int searchX = 16, searchY = 3;
        int best = int.MaxValue, second = int.MaxValue, bx = 0, by = 0;
        for (int dy = -searchY; dy <= searchY; dy++)
        for (int dx = -searchX; dx <= searchX; dx++)
        {
            int tx = x + dx, ty = y + dy;
            int score = Score(tx, ty);
            if (score >= best) continue;
            (best, bx, by) = (score, tx, ty);
        }
        const int samples = (2 * Radius + 1) * (2 * Radius + 1) * 4;
        if (best > samples * 20 * 20 || Math.Abs(bx - x) == searchX || Math.Abs(by - y) == searchY) return null;
        for (int ty = y - searchY; ty <= y + searchY; ty++)
        for (int tx = x - searchX; tx <= x + searchX; tx++)
            if (Math.Abs(bx - tx) > 1 || Math.Abs(by - ty) > 1)
                second = Math.Min(second, Score(tx, ty));
        if (second - best < Math.Max(samples * 4, best / 4)) return null;
        if (best == 0) return new(bx, by);
        return new(bx + Refine(Score(bx - 1, by), Score(bx + 1, by)),
            by + Refine(Score(bx, by - 1), Score(bx, by + 1)));

        float Refine(int before, int after)
        {
            if (before == int.MaxValue || after == int.MaxValue) return 0;
            float curvature = before - 2f * best + after;
            return curvature > 0 ? Math.Clamp((before - after) / (2 * curvature), -.5f, .5f) : 0;
        }

        int Score(int tx, int ty)
        {
            if (tx < Radius || tx >= to.Width - Radius || ty < Radius || ty >= to.Height - Radius ||
                to.Bytes![4 * (ty * to.Width + tx) + 3] < 128) return int.MaxValue;
            int error = 0;
            for (int row = -Radius; row <= Radius; row++)
            {
                int i = 4 * ((y + row) * from.Width + x - Radius);
                int j = 4 * ((ty + row) * to.Width + tx - Radius);
                for (int channel = 0; channel < 4 * (2 * Radius + 1); channel++)
                {
                    int diff = from.Bytes![i + channel] - to.Bytes[j + channel];
                    error += diff * diff;
                }
            }
            return error;
        }
    }

    private static bool Textured(TextureCaptureData image, int x, int y)
    {
        var bytes = image.Bytes!;
        int i = 4 * (y * image.Width + x);
        return bytes[i + 3] >= 128 && (Contrast(i - 4 * Radius) >= 24 || Contrast(i + 4 * Radius) >= 24 ||
            Contrast(i - 4 * Radius * image.Width) >= 24 || Contrast(i + 4 * Radius * image.Width) >= 24);

        int Contrast(int j) => Math.Abs(bytes[i] - bytes[j]) + Math.Abs(bytes[i + 1] - bytes[j + 1]) +
            Math.Abs(bytes[i + 2] - bytes[j + 2]) + Math.Abs(bytes[i + 3] - bytes[j + 3]);
    }

    private static int Count(TextureCaptureData image, out int minX, out int maxX)
    {
        int count = 0;
        minX = image.Width;
        maxX = -1;
        for (int i = 3; i < image.Bytes!.Length; i += 4)
        {
            if (image.Bytes[i] < 128) continue;
            int x = i / 4 % image.Width;
            minX = Math.Min(x, minX);
            maxX = Math.Max(x, maxX);
            count++;
        }
        return count;
    }

    private static float Percentile(List<float> values, float fraction)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        return values[(int)MathF.Round((values.Count - 1) * fraction)];
    }
}
