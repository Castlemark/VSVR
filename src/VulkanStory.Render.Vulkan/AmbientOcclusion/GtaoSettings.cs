using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace VulkanStory.Render.Vulkan.AmbientOcclusion;

/// <summary>The per-slice integration (docs/vulkan.md#ambient-occlusion C.3, C.13).</summary>
internal enum GtaoIntegration : uint
{
    /// <summary>32-sector bitmask with cosine-CDF sector boundaries (C.4); the default.</summary>
    BitmaskCosine = 0,
    /// <summary>32-sector bitmask with sectors uniform in angle (Therrien's original).</summary>
    BitmaskUniform = 1,
    /// <summary>XeGTAO's analytic horizon integral, unchanged.</summary>
    Horizon = 2,
}

/// <summary>The thickness model of the bitmask (C.5, C.13). WIDTH is not implemented.</summary>
internal enum GtaoThickness : uint
{
    Constant = 0,
    /// <summary>Grows linearly with view distance.</summary>
    Distance = 1,
    /// <summary>Distance-scaled and randomised per sample; the default.</summary>
    Random = 2,
}

/// <summary>The quality presets of C.2 / C.12: slices x steps per side.</summary>
internal enum GtaoPreset
{
    /// <summary>1x2 (4 fetches).</summary>
    Low,
    /// <summary>2x2 (8 fetches); handheld candidate A at render resolution.</summary>
    Medium,
    /// <summary>3x3 (18 fetches); the discrete preset.</summary>
    High,
    /// <summary>9x3 (54 fetches), two denoise passes; screenshots.</summary>
    Ultra,
}

/// <summary>The compose tone (C.11): the albedo hook for a later multi-bounce term.</summary>
internal enum GtaoTone
{
    Linear,
    /// <summary>GTAO 2016 eq. 10; refused unless an albedo texture is bound.</summary>
    MultiBounce,
}

/// <summary>Specialization constant ids; <c>shaders/native/gtao/common.glsl</c> is the source of truth.</summary>
internal static class GtaoSpecialization
{
    public const int Integration = 0;
    public const int SliceCount = 1;
    public const int StepsPerSlice = 2;
    public const int Thickness = 3;
    public const int ClassChannel = 4;
    public const int NoiseCycle = 5;
    public const int NormalEdges = 6;
    public const int FinalApply = 7;

    /// <summary>One more than the highest id: the length of a specialization array.</summary>
    public const int Count = 8;
}

/// <summary>
/// Everything the AO passes are parameterised by: the preset's counts, the C.13 variants
/// (specialization constants) and the uniforms (push constants). Pure, so the packing
/// and the environment overrides are testable without a device.
/// </summary>
internal sealed record GtaoSettings
{
    public const int PushConstantBytes = 80;

    /// <summary>Number of angular sampling slices used by the AO specialization.</summary>
    public uint SliceCount { get; init; } = 2;
    /// <summary>Number of depth samples per side in each AO slice.</summary>
    public uint StepsPerSlice { get; init; } = 2;
    /// <summary>Number of spatial denoise passes before AO composition.</summary>
    public uint DenoisePasses { get; init; } = 1;
    /// <summary>Selected per-slice horizon or bitmask integration model.</summary>
    public GtaoIntegration Integration { get; init; } = GtaoIntegration.BitmaskCosine;
    /// <summary>Selected sample-thickness model for bitmask occlusion.</summary>
    public GtaoThickness Thickness { get; init; } = GtaoThickness.Random;
    /// <summary>Whether the material-class channel distinguishes thin occluders.</summary>
    public bool ClassChannel { get; init; } = true;
    /// <summary>64 (XeGTAO) or 61, coprime with the 8 and 32 jitter phases (C.7).</summary>
    public uint NoiseCycle { get; init; } = 64;
    /// <summary>Whether AO denoise specialization includes normal-edge weighting.</summary>
    public bool NormalEdges { get; init; }
    /// <summary>Composition tone mode; MultiBounce requires an albedo input.</summary>
    public GtaoTone Tone { get; init; } = GtaoTone.Linear;

    /// <summary>Effect radius in blocks (C.2: start 0.75, tuned in D).</summary>
    public float EffectRadius { get; init; } = 0.75f;
    /// <summary>Multiplier applied to the configured AO effect radius.</summary>
    public float RadiusMultiplier { get; init; } = 1.457f;
    /// <summary>AO radius-falloff range passed to the compute push constants.</summary>
    public float FalloffRange { get; init; } = 0.615f;
    /// <summary>Measurement only (C.11): 1.0 is the physically meaningful value.</summary>
    public float FinalValuePower { get; init; } = 1.0f;
    /// <summary>Power used to distribute AO sample steps within the radius.</summary>
    public float SampleDistributionPower { get; init; } = 2.0f;
    /// <summary>Offset controlling AO depth-mip selection.</summary>
    public float DepthMipSamplingOffset { get; init; } = 3.30f;
    /// <summary>Solid surfaces, blocks (C.5: a fence post is 0.125-0.25, a block 1).</summary>
    public float ThicknessSolid { get; init; } = 0.5f;
    /// <summary>The thin class, blocks (C.5).</summary>
    public float ThicknessThin { get; init; } = 0.05f;
    /// <summary>Thickness growth per block of view distance; a starting value for D.</summary>
    public float ThicknessDistanceScale { get; init; } = 1f / 64f;
    /// <summary>Vanilla ssao.fsh's fade: clamp(1.2 - z / 250, 0, 1).</summary>
    public float FarFadeBias { get; init; } = 1.2f;
    /// <summary>View-distance divisor for the retained far AO fade.</summary>
    public float FarFadeDistance { get; init; } = 250f;
    /// <summary>AO spatial denoise blur parameter.</summary>
    public float DenoiseBlurBeta { get; init; } = 1.2f;

    /// <summary>
    /// The preset's counts. With a temporal accumulator one denoise pass (XeGTAO v1.21,
    /// Bevy); without it two (C.7/C.8); Ultra always two (the screenshot row of C.12).
    /// </summary>
    public static GtaoSettings ForPreset(GtaoPreset preset, bool temporal)
    {
        (uint slices, uint steps) = preset switch
        {
            GtaoPreset.Low => (1u, 2u),
            GtaoPreset.Medium => (2u, 2u),
            GtaoPreset.High => (3u, 3u),
            _ => (9u, 3u),
        };
        uint passes = preset == GtaoPreset.Ultra || !temporal ? 2u : 1u;
        return new GtaoSettings { SliceCount = slices, StepsPerSlice = steps, DenoisePasses = passes };
    }

    /// <summary>
    /// Temporal upscalers do not denoise the AO buffer. Keep an explicit Low choice,
    /// but give the default Medium setting XeGTAO's 18-sample quality and use two
    /// spatial denoise passes before AO enters the scene color.
    /// </summary>
    public static GtaoSettings ForUpscaler(GtaoPreset preset) =>
        ForPreset(preset == GtaoPreset.Medium ? GtaoPreset.High : preset, temporal: false);

    /// <summary>The persisted preset name ("low", "medium", "high", "ultra"); anything else is Medium.</summary>
    public static GtaoPreset ParsePreset(string? name) => (name ?? "").Trim().ToLowerInvariant() switch
    {
        "low" => GtaoPreset.Low,
        "high" => GtaoPreset.High,
        "ultra" => GtaoPreset.Ultra,
        _ => GtaoPreset.Medium,
    };

    /// <summary>
    /// The C.13 measurement variants from the environment (never persisted):
    /// <c>VULKANSTORY_AO_INTEGRATION</c> (bitmask-cos | bitmask-uniform | horizon),
    /// <c>VULKANSTORY_AO_THICKNESS</c> (const | dist | random), <c>VULKANSTORY_AO_CLASS_CHANNEL</c> (0 | 1),
    /// <c>VULKANSTORY_AO_NOISE_CYCLE</c> (64 | 61), <c>VULKANSTORY_AO_DENOISE_PASSES</c> (1 | 2 | 3),
    /// <c>VULKANSTORY_AO_NORMAL_EDGES</c> (0 | 1), <c>VULKANSTORY_AO_TONE</c> (linear | multibounce),
    /// <c>VULKANSTORY_AO_FINAL_POWER</c> and <c>VULKANSTORY_AO_RADIUS</c>. Unrecognised values keep the setting.
    /// </summary>
    public GtaoSettings WithEnvironment(Func<string, string?> variable)
    {
        GtaoSettings result = this;
        switch (variable("VULKANSTORY_AO_INTEGRATION")?.Trim().ToLowerInvariant())
        {
            case "bitmask-cos": result = result with { Integration = GtaoIntegration.BitmaskCosine }; break;
            case "bitmask-uniform": result = result with { Integration = GtaoIntegration.BitmaskUniform }; break;
            case "horizon": result = result with { Integration = GtaoIntegration.Horizon }; break;
        }
        switch (variable("VULKANSTORY_AO_THICKNESS")?.Trim().ToLowerInvariant())
        {
            case "const": result = result with { Thickness = GtaoThickness.Constant }; break;
            case "dist": result = result with { Thickness = GtaoThickness.Distance }; break;
            case "random": result = result with { Thickness = GtaoThickness.Random }; break;
        }
        switch (variable("VULKANSTORY_AO_CLASS_CHANNEL")?.Trim())
        {
            case "0": result = result with { ClassChannel = false }; break;
            case "1": result = result with { ClassChannel = true }; break;
        }
        switch (variable("VULKANSTORY_AO_NOISE_CYCLE")?.Trim())
        {
            case "64": result = result with { NoiseCycle = 64 }; break;
            case "61": result = result with { NoiseCycle = 61 }; break;
        }
        switch (variable("VULKANSTORY_AO_DENOISE_PASSES")?.Trim())
        {
            case "1": result = result with { DenoisePasses = 1 }; break;
            case "2": result = result with { DenoisePasses = 2 }; break;
            case "3": result = result with { DenoisePasses = 3 }; break;
        }
        switch (variable("VULKANSTORY_AO_NORMAL_EDGES")?.Trim())
        {
            case "0": result = result with { NormalEdges = false }; break;
            case "1": result = result with { NormalEdges = true }; break;
        }
        switch (variable("VULKANSTORY_AO_TONE")?.Trim().ToLowerInvariant())
        {
            case "linear": result = result with { Tone = GtaoTone.Linear }; break;
            case "multibounce": result = result with { Tone = GtaoTone.MultiBounce }; break;
        }
        if (TryParsePositive(variable("VULKANSTORY_AO_FINAL_POWER"), out float power)) result = result with { FinalValuePower = power };
        if (TryParsePositive(variable("VULKANSTORY_AO_RADIUS"), out float radius)) result = result with { EffectRadius = radius };
        return result;
    }

    private static bool TryParsePositive(string? text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0f && float.IsFinite(value);

    /// <summary>
    /// The tone the compose pass may use: <see cref="GtaoTone.MultiBounce" /> needs a real
    /// albedo (the scene colour here is lit LDR radiance, C.11), so without an albedo
    /// texture it is refused and <paramref name="refusal" /> says why.
    /// </summary>
    public GtaoTone EffectiveTone(int albedoTexture, out string? refusal)
    {
        refusal = null;
        if (Tone != GtaoTone.MultiBounce || albedoTexture != 0) return Tone;
        refusal = "multi-bounce AO needs an albedo texture; the scene colour is lit radiance, so the linear tone is used";
        return GtaoTone.Linear;
    }

    /// <summary>The main pass's specialization values, indexed by <see cref="GtaoSpecialization" /> id.</summary>
    public void WriteMainSpecialization(Span<uint> values)
    {
        values[GtaoSpecialization.Integration] = (uint)Integration;
        values[GtaoSpecialization.SliceCount] = Math.Max(1, SliceCount);
        values[GtaoSpecialization.StepsPerSlice] = Math.Max(1, StepsPerSlice);
        values[GtaoSpecialization.Thickness] = (uint)Thickness;
        values[GtaoSpecialization.ClassChannel] = ClassChannel ? 1u : 0u;
        values[GtaoSpecialization.NoiseCycle] = Math.Max(1, NoiseCycle);
        values[GtaoSpecialization.NormalEdges] = NormalEdges ? 1u : 0u;
        values[GtaoSpecialization.FinalApply] = 1u;
    }

    /// <summary>The 80-byte push block of <c>common.glsl</c>, in declaration order.</summary>
    public void WritePushConstants(Span<byte> destination, GtaoProjection projection, uint noiseIndex)
    {
        Span<uint> words = MemoryMarshal.Cast<byte, uint>(destination);
        words[0] = BitConverter.SingleToUInt32Bits(projection.DepthUnpackMul);
        words[1] = BitConverter.SingleToUInt32Bits(projection.DepthUnpackAdd);
        words[2] = BitConverter.SingleToUInt32Bits(projection.NdcToViewMulX);
        words[3] = BitConverter.SingleToUInt32Bits(projection.NdcToViewMulY);
        words[4] = BitConverter.SingleToUInt32Bits(projection.NdcToViewAddX);
        words[5] = BitConverter.SingleToUInt32Bits(projection.NdcToViewAddY);
        words[6] = BitConverter.SingleToUInt32Bits(EffectRadius);
        words[7] = BitConverter.SingleToUInt32Bits(FalloffRange);
        words[8] = BitConverter.SingleToUInt32Bits(RadiusMultiplier);
        words[9] = BitConverter.SingleToUInt32Bits(FinalValuePower);
        words[10] = BitConverter.SingleToUInt32Bits(SampleDistributionPower);
        words[11] = BitConverter.SingleToUInt32Bits(DepthMipSamplingOffset);
        words[12] = BitConverter.SingleToUInt32Bits(ThicknessSolid);
        words[13] = BitConverter.SingleToUInt32Bits(ThicknessThin);
        words[14] = BitConverter.SingleToUInt32Bits(ThicknessDistanceScale);
        words[15] = BitConverter.SingleToUInt32Bits(FarFadeBias);
        words[16] = BitConverter.SingleToUInt32Bits(1f / FarFadeDistance);
        words[17] = noiseIndex;
        words[18] = BitConverter.SingleToUInt32Bits(DenoiseBlurBeta);
        words[19] = 0;
    }
}
