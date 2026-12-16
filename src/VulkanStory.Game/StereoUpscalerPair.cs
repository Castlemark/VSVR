using VulkanStory.Contracts;
using VulkanStory.Render.Vulkan;
using VulkanStory.Settings;

namespace VulkanStory.Game;

/// <summary>Owns two independent views of one negotiated provider on the Vulkan initialization thread.</summary>
internal sealed class StereoUpscalerPair : IDisposable
{
    internal static bool Qualified(string provider) => provider is "dlss" or "fsr3" or "fsr4" or "xess";

    private readonly IUpscalerBackend[] eyes;
    private readonly UpscalerPlan[] plans = new UpscalerPlan[2];

    private StereoUpscalerPair(RuntimeUpscalers registry, string provider, Action<string> log)
    {
        IUpscalerBackend Create() => provider switch
        {
            "dlss" => registry.CreateDlssView(),
            "xess" => new XessBackend(log),
            "fsr3" => new Fsr3Backend(log),
            "fsr4" => new Fsr4Backend(log),
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        var first = Create();
        try { eyes = [first, Create()]; }
        catch { first.Dispose(); throw; }
    }

    internal string Provider => eyes[0].Id;
    internal string Quality => plans[0].Quality;
    internal int Phases => TemporalMath.JitterPhaseCount(1f / Math.Min(plans[0].RenderScale, plans[1].RenderScale));
    internal string? Failure { get; set; }
    internal UpscalerPlan Plan(int eye) => plans[eye];
    internal long? DlssFeature(int eye) => (eyes[eye] as DlssBackend)?.FeatureHandle.ToInt64();

    /// <summary>Open one fixed pair after device negotiation; replace it when either extent or quality changes.</summary>
    internal static StereoUpscalerPair? TryOpen(VulkanDevice device, RuntimeUpscalers registry, string provider,
        (int Width, int Height) left, (int Width, int Height) right, string quality,
        float lodBiasOffset, Action<string> log, out string? error)
    {
        error = Qualified(provider) ? registry.Unavailable(provider) : "not verified for VR";
        if (error != null) return null;
        // The backend silently maps unknown tokens to Quality.
        if (!RendererChoices.Contains("UpscalerQuality", quality, xess: provider == "xess"))
        {
            error = $"Unknown {provider} quality: {quality}";
            return null;
        }

        device.UpscalerHandles(out nint instance, out nint physical, out nint logical);
        var pair = new StereoUpscalerPair(registry, provider, log);
        bool opened = false;
        try
        {
            for (int eye = 0; eye < 2; eye++)
            {
                var size = eye == 0 ? left : right;
                var backend = pair.eyes[eye];
                if (!backend.BringUp(device, instance, physical, logical) ||
                    !backend.TryPlan(size.Width, size.Height, quality, lodBiasOffset, out var plan))
                {
                    error = $"{provider} eye {eye}: {backend.Unavailable ?? "context or sizing refused"}";
                    return null;
                }
                if (quality == "dlaa"
                    ? (plan.RenderWidth, plan.RenderHeight) != size
                    : plan.RenderWidth >= size.Width || plan.RenderHeight >= size.Height)
                {
                    error = $"{provider} eye {eye}: unexpected {quality} dimensions {plan.RenderWidth}x{plan.RenderHeight}";
                    return null;
                }
                pair.plans[eye] = plan;
                log($"Stereo {provider}/{quality} eye={eye} plan={plan.RenderWidth}x{plan.RenderHeight} -> {size.Width}x{size.Height}");
            }
            opened = true;
            return pair;
        }
        finally
        {
            if (!opened) pair.Dispose();
        }
    }

    /// <summary>Supply this eye's prepared motion and temporal reset, including after rejected submissions.</summary>
    internal bool Evaluate(int eye, in UpscalerFrame frame, out string? error) =>
        eyes[eye].Evaluate(plans[eye], frame, out error);

    public void Dispose()
    {
        try { eyes[0].Dispose(); }
        finally { eyes[1].Dispose(); }
    }
}
