namespace VulkanStory.Settings;

internal sealed record ImageSize(int Width, int Height, int OutputWidth, int OutputHeight)
{
    public override string ToString() => $"{Width}x{Height} -> {OutputWidth}x{OutputHeight}";
}

// Linked into both assemblies. Only its JSON representation crosses the runtime bridge.
internal sealed record ImageStatus(string Requested, string Quality, string? Preset,
    string Effective, string? EffectiveQuality, string? Reason, bool Stereo, bool Submitted,
    string? ControlledProvider, string? ControlledQuality, ImageSize? Desktop, ImageSize? Left, ImageSize? Right,
    bool Taa, bool MotionValid, bool HistoryReusable)
{
    private string Reconstruction() => !Submitted ? "no world pair submitted" :
        Effective != "off" ? Selection(Effective, EffectiveQuality) :
        Stereo ? (Taa ? "Native (TAA)" : "Native (spatial)") : Taa ? "built-in TAA" : "spatial";

    private static string Selection(string provider, string? quality)
    {
        string name = RendererChoices.Get("Upscaler").FirstOrDefault(item => item.Value == provider).Label ?? provider;
        if (provider == "off" || quality == null) return name;
        string mode = RendererChoices.Get("UpscalerQuality", provider == "xess")
            .FirstOrDefault(item => item.Value == quality).Label ?? quality;
        return $"{name} / {mode}";
    }

    internal string Summary(bool vr)
    {
        string request = "Requested: " + Selection(Requested, Quality);
        if (vr && !Stereo) return request + "\nVR inactive";
        string mode = ControlledProvider != null && Effective == ControlledProvider ? "Controlled" : Stereo ? "VR" : "Desktop";
        string result = request + $"\n{mode}: " + (Submitted ? Reconstruction() : "no world pair");
        if (Stereo && Left != null && Right != null)
            result += Left == Right ? $"\nBoth eyes: {Left}" : $"\nL  {Left}\nR  {Right}";
        else if (Desktop != null) result += "\n" + Desktop;
        if (Reason != null)
            result += "\n" + (Reason.Length > 48 ? Reason[..45] + "..." : Reason).ReplaceLineEndings(" ");
        return result;
    }

    internal string Diagnostics()
    {
        string text = $"Upscaler requested: {Requested} / {Quality}" +
            (Preset == null ? "" : "; model preset: " + Preset.ToUpperInvariant()) +
            "; evaluated: " + Effective + (EffectiveQuality == null ? "" : " / " + EffectiveQuality);
        if (ControlledProvider != null) text += "\nControlled trial requested: " + Selection(ControlledProvider, ControlledQuality);
        if (Reason != null) text += "\nReconstruction reason: " + Reason;
        if (Stereo)
            text += "\nVR reconstruction: " + Reconstruction() +
                (Left == null ? "\nEye targets not allocated" : $"\nLeft eye: {Left}\nRight eye: {Right}") +
                "\nStereo history: " + (HistoryReusable ? "reusable" : "not reusable");
        else text += "\nRender resolution: " + (Desktop?.ToString() ?? "targets not allocated");
        return text + "\nTAA resolve: " + (Taa ? "completed" : "off") + "; motion: " +
            (MotionValid ? "current" : "unavailable");
    }
}

/// <summary>Inclusive bounds of one numeric renderer setting, its nonfinite fallback, and its slider step/scale in the settings panel.</summary>
internal readonly record struct RendererRange(float Min, float Max, float Fallback, int Step, float Scale)
{
    /// <summary>Clamps a finite value into the range; a nonfinite value uses the fallback.</summary>
    internal float Clamp(float value) => float.IsFinite(value) ? Math.Clamp(value, Min, Max) : Fallback;
    /// <summary>Clamps an integer setting into the range.</summary>
    internal int Clamp(int value) => Math.Clamp(value, (int)Min, (int)Max);
    /// <summary>Slider minimum in scaled integer units.</summary>
    internal int SliderMin => (int)MathF.Round(Min * Scale);
    /// <summary>Slider maximum in scaled integer units.</summary>
    internal int SliderMax => (int)MathF.Round(Max * Scale);
}

/// <summary>One source of supported renderer-setting values, numeric ranges and their GUI labels.</summary>
internal static class RendererChoices
{
    internal static (float Enter, float Release) SneakDistances(float enter, float release)
    {
        enter = MathF.Round(Range("VrSneakEnterCm").Clamp(enter));
        return (enter, Math.Min(enter - 1, MathF.Round(Range("VrSneakReleaseCm").Clamp(release))));
    }

    private static readonly (string Value, string Label)[] Upscalers = [("off", "Off"), ("dlss", "DLSS"), ("xess", "XeSS"), ("fsr3", "FSR 3.1"), ("fsr4", "FSR 4")];
    private static readonly (string Value, string Label)[] Quality = [("dlaa", "Native AA"), ("quality", "Quality"), ("balanced", "Balanced"), ("performance", "Performance"), ("ultraperformance", "Ultra Performance")];
    private static readonly (string Value, string Label)[] XessQuality = [("dlaa", "Native AA"), ("ultraqualityplus", "Ultra Quality+"), ("ultraquality", "Ultra Quality"), ("quality", "Quality"), ("balanced", "Balanced"), ("performance", "Performance"), ("ultraperformance", "Ultra Performance")];
    private static readonly (string Value, string Label)[] Generation = [("off", "Off"), ("dlss", "DLSS-G"), ("xess", "XeSS-FG"), ("fsr3", "FSR 3 FG")];
    private static readonly (string Value, string Label)[] DlssPresets = [("default", "Default"), ("j", "J"), ("k", "K"), ("l", "L"), ("m", "M")];
    private static readonly (string Value, string Label)[] Multipliers = [("2", "2x"), ("3", "3x"), ("4", "4x"), ("5", "5x"), ("6", "6x")];
    private static readonly (string Value, string Label)[] Latency = [("off", "Off"), ("on", "On"), ("boost", "Boost")];
    private static readonly (string Value, string Label)[] Occlusion = [("auto", "Auto"), ("vanilla", "SSAO"), ("gtao", "GTAO")];
    private static readonly (string Value, string Label)[] OcclusionQuality = [("low", "Low"), ("medium", "Medium"), ("high", "High"), ("ultra", "Ultra")];
    private static readonly (string Value, string Label)[] WorldgenWorkers = [("auto", "Auto"), ("off", "Off"), ("1", "1 worker"), ("2", "2 workers"), ("3", "3 workers")];

    private static readonly RendererRange RenderScale = new(.25f, 1f, 1f, 5, 100);
    private static readonly RendererRange TaaSharpness = new(0f, 1f, .2f, 5, 100);
    private static readonly RendererRange TaaMipBias = new(-2f, 0f, -.5f, 1, 10);
    private static readonly RendererRange UpscalerLodBiasOffset = new(0f, 1f, 1f, 5, 100);
    private static readonly RendererRange FrameGenerationMultiplier = new(2f, 6f, 2f, 1, 1);
    private static readonly RendererRange EntityShadowDistance = new(16f, 256f, 80f, 8, 1);
    private static readonly RendererRange DroppedItemDistance = new(16f, 256f, 64f, 8, 1);
    private static readonly RendererRange ChiselLodDistance = new(16f, 256f, 48f, 8, 1);
    private static readonly RendererRange ParticleQuantityPercent = new(0f, 100f, 50f, 5, 1);
    private static readonly RendererRange ParticleSpawnLimit = new(0f, 4096f, 256f, 64, 1);
    private static readonly RendererRange ParticlePoolLimit = new(0f, 65536f, 8192f, 1024, 1);

    /// <summary>Returns supported values and labels; XeSS adds its SDK-specific quality choices.</summary>
    /// <param name="key">Renderer setting name shared by commands and the settings panel.</param>
    /// <param name="xess">Whether quality values should include XeSS-specific modes.</param>
    /// <returns>Shared supported values and user-facing labels; callers must not mutate the underlying array.</returns>
    /// <exception cref="ArgumentException">The setting name has no defined choices.</exception>
    internal static IReadOnlyList<(string Value, string Label)> Get(string key, bool xess = false) => key switch
    {
        "Upscaler" => Upscalers,
        "UpscalerQuality" => xess ? XessQuality : Quality,
        "FrameGeneration" => Generation,
        "DlssPreset" => DlssPresets,
        "FrameGenerationMultiplier" => Multipliers,
        "LowLatencyMode" => Latency,
        "AmbientOcclusion" => Occlusion,
        "AmbientOcclusionPreset" => OcclusionQuality,
        "WorldgenWorkers" => WorldgenWorkers,
        _ => throw new ArgumentException("Unknown renderer choice: " + key),
    };

    /// <summary>Whether a value is one of the supported choices, compared ordinally.</summary>
    /// <param name="key">Renderer setting name accepted by <see cref="Get" />.</param>
    /// <param name="value">Candidate canonical value.</param>
    /// <param name="xess">Whether quality values should include XeSS-specific modes.</param>
    internal static bool Contains(string key, string? value, bool xess = false)
    {
        foreach (var (choice, _) in Get(key, xess))
            if (string.Equals(choice, value, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Returns the supported numeric range of a renderer setting.</summary>
    /// <param name="key">Renderer setting name shared by normalization, commands and the settings panel.</param>
    /// <exception cref="ArgumentException">The setting name has no defined range.</exception>
    internal static RendererRange Range(string key) => key switch
    {
        "RenderScale" => RenderScale,
        "TaaSharpness" => TaaSharpness,
        "TaaMipBias" => TaaMipBias,
        "UpscalerLodBiasOffset" => UpscalerLodBiasOffset,
        "FrameGenerationMultiplier" => FrameGenerationMultiplier,
        "EntityShadowDistance" => EntityShadowDistance,
        "DroppedItemDistance" => DroppedItemDistance,
        "ChiselLodDistance" => ChiselLodDistance,
        "ParticleQuantityPercent" => ParticleQuantityPercent,
        "ParticleSpawnLimit" => ParticleSpawnLimit,
        "ParticlePoolLimit" => ParticlePoolLimit,
        "VrPanelRaiseCm" or "VrPanelRecessCm" => new(0, 5, 2.6f, 1, 10),
        "VrPanelThicknessCm" => new(0, 5, 1, 1, 10),
        "VrControlLiftCm" => new(0, 9, 5.2f, 1, 10),
        "VrItemLiftCm" => new(0, 5, 2, 1, 10),
        "VrPreviewLiftCm" => new(0, 10, 4, 1, 10),
        "VrRaisedArtworkOpacityPercent" => new(0, 100, 100, 1, 1),
        "VrMapHeightCm" => new(10, 40, 10, 1, 10),
        "VrLeanDistanceCm" => new(0, 40, 20, 1, 1),
        "VrSneakEnterCm" => new(5, 60, 20, 1, 1),
        "VrSneakReleaseCm" => new(1, 59, 10, 1, 1),
        "VrHudDistanceCm" => new(10, 80, 30, 1, 1),
        _ => throw new ArgumentException("Unknown renderer range: " + key),
    };
}
