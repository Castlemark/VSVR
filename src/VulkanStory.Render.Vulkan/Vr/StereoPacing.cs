namespace VulkanStory.Render.Vulkan.Vr;

internal sealed class StereoPacing(bool halfRate)
{
    private float? refresh;
    internal float? ActiveRefresh => refresh;
    private string request = "";
    private float? Target => halfRate ? refresh / 2 : refresh;
    private readonly double[] times = new double[33];
    private int count, next;

    internal void BeginSession(Func<float, bool>? requestRefresh)
    {
        refresh = null;
        ResetSamples();
        request = !halfRate ? "" : requestRefresh is null ? " (request unavailable)" :
            requestRefresh(120) ? " (120 Hz requested)" : " (120 Hz refused)";
    }

    internal void ObserveRefresh(float hz)
    {
        float? observed = float.IsFinite(hz) && hz > 0 ? hz : null;
        if (refresh != observed) ResetSamples();
        refresh = observed;
    }

    internal void ResetSamples() => count = next = 0;

    internal void Submitted(double milliseconds)
    {
        times[next] = milliseconds;
        next = (next + 1) % times.Length;
        count = Math.Min(times.Length, count + 1);
    }

    internal string Status
    {
        get
        {
            string mode = halfRate ? "Half-Rate Rendering" : "Native";
            string display = refresh is float hz ? $"{hz:0.##} Hz" : "unknown";
            string target = Target is float fps ? $"{fps:0.##} FPS" : "unknown";
            string header = $"{mode}{request}\nActive refresh: {display} | Target: {target}";
            double elapsed = count < 2 ? 0 : times[(next + times.Length - 1) % times.Length] -
                times[count == times.Length ? next : 0];
            if (elapsed <= 0) return header + "\nStereo game: unknown | Insufficient evidence";
            double mean = elapsed / (count - 1);
            double measured = 1000 / mean;
            string verdict = Target is not float goal || count < times.Length ? "Insufficient evidence" :
                Math.Abs(measured - goal) <= goal * .05 ? "On target" :
                halfRate ? "Half-rate not active" : "Off target";
            return header + FormattableString.Invariant($"\nStereo game: {measured:0.#} FPS | {mean:0.00} ms average | {verdict}");
        }
    }
}
