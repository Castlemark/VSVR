using HarmonyLib;
using Vintagestory.API.Datastructures;
using Vintagestory.Client.NoObf;
using VulkanStory.Contracts;

namespace VulkanStory.Game;

internal sealed partial class GameRenderSession
{
    private static readonly bool GameplaySurvivalMeterHarness = DialogWorkspaceHarness.Enabled &&
        Environment.GetEnvironmentVariable("VULKANSTORY_GAMEPLAY_SURVIVAL_METER_HARNESS") == "1";
    private readonly (string Tree, string Key, string Max, float Original)[] survivalFixture = new
        (string, string, string, float)[3];
    private readonly SurvivalEye?[] survivalEyes = new SurvivalEye?[2];
    private SurvivalEye?[]? highSurvivalEyes;
    private int survivalFrames;
    private HudStatbar? fixtureStatbar;
    private ClientMain? survivalWorld;
    private Action<HudStatbar, float>? tickFixtureStatbar;
    private IAttribute? previousHealth;

    private void PrepareGameplaySurvivalMeterScenario(ClientMain world)
    {
        var attributes = world.player.Entity.WatchedAttributes;
        Bind(0, "health", "currenthealth", "maxhealth");
        Bind(1, "hunger", "currentsaturation", "maxsaturation");
        Bind(2, "oxygen", "currentoxygen", "maxoxygen");
        fixtureStatbar = scenarioGui!.LoadedGuis(world)!.OfType<HudStatbar>().Single();
        tickFixtureStatbar = AccessTools.MethodDelegate<Action<HudStatbar, float>>(
            AccessTools.DeclaredMethod(typeof(HudStatbar), "OnGameTick", [typeof(float)]));
        previousHealth = attributes.GetTreeAttribute("health")["previousHealthValue"]?.Clone();
        survivalWorld = world;

        void Bind(int index, string tree, string current, string max)
        {
            var source = attributes.GetTreeAttribute(tree)
                ?? throw new InvalidOperationException($"Stock {tree} fixture is unavailable.");
            var maximum = source.GetFloat(max);
            Require(maximum > 0, $"Stock {tree} fixture has no positive maximum.");
            survivalFixture[index] = (tree, current, max, source.GetFloat(current));
        }
    }

    internal void UpdateSurvivalMeterFixture(HudStatbar actual)
    {
        if (headlessDone || survivalWorld == null || !ReferenceEquals(actual, fixtureStatbar)) return;
        var attributes = survivalWorld.player.Entity.WatchedAttributes;
        bool low = highSurvivalEyes != null;
        for (int i = 0; i < survivalFixture.Length; i++)
        {
            var (branch, key, max, _) = survivalFixture[i];
            var tree = attributes.GetTreeAttribute(branch);
            // Client-only changes, without sending packets or dirty notifications.
            tree.SetFloat(key, tree.GetFloat(max) * (low ? .4f : i == 2 ? 1f : .85f));
        }
        // Avoid conflating the stock damage history overlay with the current
        // fill. Drive the real statbar tick even when hidden-frame timing skips it.
        attributes.GetTreeAttribute("health").SetFloat("previousHealthValue", 0);
        tickFixtureStatbar!(actual, 0);
    }

    private void RestoreGameplaySurvivalMeterScenario()
    {
        if (survivalWorld == null) return;
        var attributes = survivalWorld.player.Entity.WatchedAttributes;
        survivalWorld = null;
        foreach (var (tree, key, _, original) in survivalFixture)
            attributes.GetTreeAttribute(tree)?.SetFloat(key, original);
        var health = attributes.GetTreeAttribute("health");
        if (previousHealth == null) health.RemoveAttribute("previousHealthValue");
        else health["previousHealthValue"] = previousHealth;
        tickFixtureStatbar!(fixtureStatbar!, 0);
    }

    private TextureCaptureData? CaptureSurvivalMeterEyeBefore() =>
        GameplaySurvivalMeterHarness && workspaceStageStarted && !headlessDone && survivalFrames >= 6
            ? ReadSurvivalMeterEye() : null;

    private TextureCaptureData ReadSurvivalMeterEye() =>
        Device.ReadTextureForParity(Device.DefaultColorTextureId)
        ?? throw new InvalidOperationException("Could not read the final survival meter eye.");

    private void RecordSurvivalMeterEye(int eye, TextureCaptureData before)
    {
        var after = ReadSurvivalMeterEye();
        int left = after.Width, right = -1, bottom = after.Height;
        var red = new int[after.Width];
        var olive = new int[after.Width];
        var blue = new int[after.Width];
        // The extra read only masks the world. The assertions use projected
        // colors and locations from the final eye, not the HUD capture.
        // Parity reads native row order: the lower HUD has smaller row indices.
        for (int y = after.Height / 5; y < after.Height / 2; y++)
        for (int x = 0; x < after.Width; x++)
        {
            int p = (y * after.Width + x) * 4;
            if (!PixelChanged(before.Bytes!, after.Bytes!, p)) continue;
            bottom = Math.Min(y, bottom);
        }
        for (int y = bottom; y < Math.Min(bottom + after.Height / 70, after.Height); y++)
        for (int x = 0; x < after.Width; x++)
        {
            int p = (y * after.Width + x) * 4;
            if (!PixelChanged(before.Bytes!, after.Bytes!, p)) continue;
            left = Math.Min(x, left);
            right = Math.Max(x, right);
        }
        Require(right - left > 400, $"Eye {eye}: no stock hotbar surface in the final eye.");
        int center = (left + right) / 2;
        for (int y = bottom + (right - left) / 16;
            y < Math.Min(after.Height / 2, bottom + (right - left) / 5); y++)
        for (int x = Math.Max(0, left - 64); x <= Math.Min(after.Width - 1, right + 64); x++)
        {
            int p = (y * after.Width + x) * 4;
            if (!PixelChanged(before.Bytes!, after.Bytes!, p)) continue;
            var data = after.Bytes!;
            int r = data[p], g = data[p + 1], b = data[p + 2];
            bool onLeft = x < center - (right - left) / 10;
            bool onRight = x > center + (right - left) / 10;
            // The previous-health tint is translucent; measure the brighter
            // solid current fill, not the damage history underneath it.
            if (onLeft && r > 110 && r > g * 1.65 && r > b * 1.65) red[x]++;
            if (onRight && g > 65 && g > r && g > b * 1.6) olive[x]++;
            // The low-oxygen fixture fills only the leftmost portion of the
            // strip; the curved slot row can put blue stock artwork in the scan.
            if (x < left + (right - left) * .19f && b > 95 && b > r * 1.2 && b > g * 1.2) blue[x]++;
        }
        survivalEyes[eye] = new(left, right, MeasureFill(red), MeasureFill(olive), Measure(blue));

        static MeterSpan Measure(int[] samples)
        {
            int left = Array.FindIndex(samples, n => n >= 3);
            return new(left, Array.FindLastIndex(samples, n => n >= 3));
        }

        static MeterSpan MeasureFill(int[] samples)
        {
            // A wider HUD can bring nearby artwork into the color scan.
            // Measure the solid fill, not the span between isolated matches.
            MeterSpan best = new(-1, -1);
            int start = -1, last = -1;
            for (int x = 0; x < samples.Length; x++)
            {
                if (samples[x] < 3) continue;
                if (start < 0 || x - last > 3) start = x;
                last = x;
                if (last - start + 1 > best.Width) best = new(start, last);
            }
            return best;
        }
    }

    private object? ObserveGameplaySurvivalMeterScenario()
    {
        survivalFrames++;
        if (survivalEyes[0] is not { } left || survivalEyes[1] is not { } right) return null;
        var eyes = survivalEyes.ToArray();
        if (highSurvivalEyes == null)
        {
            foreach (var eye in eyes)
                Require(eye!.Health.Width > 100 && eye.Satiety.Width > 100 && eye.Oxygen.Width < 20,
                    $"Expected health and satiety filled, oxygen hidden while full: {eye}.");
            highSurvivalEyes = eyes;
            Array.Clear(survivalEyes);
            survivalFrames = 0;
            return null;
        }
        for (int i = 0; i < eyes.Length; i++)
        {
            var high = highSurvivalEyes[i]!;
            var low = eyes[i]!;
            Require(low.Health.Width > 50 && low.Health.Width < high.Health.Width * .7 &&
                low.Satiety.Width > 50 && low.Satiety.Width < high.Satiety.Width * .7 &&
                low.Oxygen.Width > 50,
                $"Eye {i}: expected both fills to shrink and oxygen to show: high {high}, low {low}.");
        }
        int rowDisparity = left.RowLeft - right.RowLeft;
        int healthDisparity = left.Health.Left - right.Health.Left;
        int satietyDisparity = left.Satiety.Right - right.Satiety.Right;
        int oxygenDisparity = left.Oxygen.Left - right.Oxygen.Left;
        Require(rowDisparity > 40 && new[] { healthDisparity, satietyDisparity, oxygenDisparity }
            .All(d => d > rowDisparity + 2 && d < rowDisparity + 16),
            $"Expected shallow relief above stock row disparity {rowDisparity}: " +
            $"health {healthDisparity}, satiety {satietyDisparity}, oxygen {oxygenDisparity}.");
        return new { high = highSurvivalEyes, low = eyes, rowDisparity, healthDisparity, satietyDisparity, oxygenDisparity };
    }

    private sealed record MeterSpan(int Left, int Right)
    {
        public int Width => Left < 0 ? 0 : Right - Left + 1;
    }

    private sealed record SurvivalEye(int RowLeft, int RowRight, MeterSpan Health, MeterSpan Satiety, MeterSpan Oxygen);
}
