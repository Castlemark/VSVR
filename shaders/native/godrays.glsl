#version 450
#if defined(OPTIMUM_VERTEX)
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require
// Native port of godrays.vsh (docs/vulkan.md).
#include "bindings.glsl"
#include "frame.glsl"
#include "specialization.glsl"
#elif defined(OPTIMUM_FRAGMENT)
#ifdef GODRAY_COVERAGE_PROBE
#extension GL_KHR_shader_subgroup_basic : require
#extension GL_KHR_shader_subgroup_ballot : require
#endif
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require
// Native port of godrays.fsh (the Optimum override in sources/shaders, docs/vulkan.md).
#include "bindings.glsl"
#include "frame.glsl"
#include "specialization.glsl"
#else
#error Select OPTIMUM_VERTEX or OPTIMUM_FRAGMENT
#endif

// Program interface of godrays (docs/vulkan.md). A fullscreen pass: one draw per
// Use(), so the push block holds only the sampler slots and every other uniform is a record member:
// godrays.vsh's seven, then godrays.fsh's one, each in declaration order.
layout(push_constant, scalar) uniform OptimumDraw
{
    OPTIMUM_SAMPLER_SLOT(sampler2D, inputTexture);
    OPTIMUM_SAMPLER_SLOT(sampler2D, glowParts);
    OPTIMUM_SAMPLER_SLOT(sampler2D, rayMask);
};

layout(set = OPTIMUM_SET_STORAGE, binding = OPTIMUM_BINDING_PROGRAM_RECORD, scalar) uniform OptimumProgram
{
    vec2 invFrameSizeIn;
    vec3 sunPosScreenIn;
    vec3 sunPos3dIn;
    vec3 playerViewVector;
    float iGlobalTimeIn;
    float directionIn;
    int dusk;

    int maxGodRaySamples;
    int useRayMask;
    vec4 outerRing;
};

#if defined(OPTIMUM_VERTEX)


layout(location = 0) out vec2 texCoord;
layout(location = 1) out vec3 sunPosScreen;
layout(location = 2) out float iGlobalTime;
layout(location = 3) out float intensity;
layout(location = 4) out float direction;

void main(void)
{
	// https://randallr.wordpress.com/2014/06/14/rendering-a-screen-covering-triangle-in-opengl
	float x = -1.0 + float((gl_VertexIndex & 1) << 2);
    float y = -1.0 + float((gl_VertexIndex & 2) << 1);
    gl_Position = vec4(x, y, 0, 1);
    texCoord = vec2((x+1.0) * 0.5, (y + 1.0) * 0.5);

	sunPosScreen = sunPosScreenIn;
	iGlobalTime = iGlobalTimeIn;

	float sunPlrAngle = (dot(sunPos3dIn, playerViewVector) + 1) / 3;

	direction = dot(sunPos3dIn, playerViewVector) >= 0 ? 1 : -1;

	// https://www.toolfk.com/online-plotter-frame/#W3sidHlwZSI6MCwiZXEiOiJtYXgoMSwxLjc1KigxLTYqYWJzKHgtMC4yMikpKSIsImNvbG9yIjoiIzAwMDAwMCJ9LHsidHlwZSI6MTAwMCwid2luZG93IjpbIi0xIiwiMSIsIjAiLCIyIl19XQ--
	float dawnMul = max(1, (1-dusk) * 2 * (1 - 6*abs(sunPos3dIn.y - 0.1)));

	// Intensity is determined by how directly the player is looking at the sun
	// above intensity 0.8 we get godrays where they shouldn't be o.o
	intensity = clamp(sunPlrAngle * dawnMul, 0, 0.8);

    // GL clip depth [-w, w] to Vulkan's [0, w]: the statement ShaderRewriter appends to every GLSL 330 vertex stage.
    gl_Position.z = (gl_Position.z + gl_Position.w) * 0.5;
}

#elif defined(OPTIMUM_FRAGMENT)


layout(location = 0) in vec2 texCoord;
layout(location = 1) in vec3 sunPosScreen;
layout(location = 2) in float iGlobalTime;
layout(location = 3) in float intensity;
layout(location = 4) in float direction;

layout(location = 0) out vec4 outColor;

#ifdef GODRAY_COVERAGE_PROBE
layout(location = 1) out vec4 coverage;
uint rayStatus = 2u; // Survivor unless the stock test rejects it.
uint laneTaps = 0u, zeroLaneTaps = 0u, groupTaps = 0u, zeroGroupTaps = 0u;

void observeTap(float filteredGlow) {
    bool realLane = !gl_HelperInvocation;
    bool zero = filteredGlow == 0.0;
    uvec4 activeLanes = subgroupBallot(realLane);
    uvec4 zeroLanes = subgroupBallot(realLane && zero);
    if (!realLane) return;
    ++laneTaps;
    if (zero) ++zeroLaneTaps;
    // A real lane implies a nonempty ballot. Charge exactly one real lane.
    if (gl_SubgroupInvocationID == subgroupBallotFindLSB(activeLanes)) {
        ++groupTaps;
        if (all(equal(activeLanes, zeroLanes))) ++zeroGroupTaps;
    }
}
#endif


// Falloff over distance
const float decay = 0.9985;

float hash(vec2 p) { return fract(sin(dot(p, vec2(41, 289)))*45758.5453); }


vec2 clampDeltas(vec2 dtuv) {
	// When looking 90 degrees away from the sun, dTuv gets very large and causes significant frame drops.
	// I presume this is because the graphics card local texture cache is no longer effective due to the large uv coord jumps
	if (length(dtuv) > 0.005) {
		dtuv = normalize(dtuv) * 0.005;
	}

	return dtuv;
}

float rayMaskPrefix(ivec2 p) {
    if (any(lessThan(p, ivec2(0)))) return 0.0;
    return texelFetch(optimumTextures2D[rayMask], p, 0).r;
}

vec2 rayEnd(vec2 uv, vec2 sdTuv, vec2 ldTuv, int samples) {
    // The first step is short; subsequent long-step weights are 0..(samples-2)/samples.
    float n = float(samples);
    float longWeight = samples > 1 ? (n - 2.0) * (n - 1.0) / (2.0 * n) : 0.0;
    return uv + (n - longWeight) * sdTuv + longWeight * ldTuv;
}

bool rayMaskEmpty(vec2 uv, vec2 end) {
    end = clamp(end, 0.0, 1.0);
    ivec2 size = textureSize(optimumTextures2D[glowParts], 0);
    // Monotone UVs keep all taps in this rectangle. Include both bilinear
    // neighbors and an extra texel on each side for accumulated rounding.
    ivec2 first = ivec2(floor(min(uv, end) * vec2(size) - 0.5)) - 1;
    ivec2 last = ivec2(floor(max(uv, end) * vec2(size) - 0.5)) + 2;
    // The primary glow texture repeats. A wrapped footprint isn't covered by one rectangle.
#ifdef GODRAY_COVERAGE_PROBE
    if (first.x < 0 || last.x >= size.x) rayStatus |= 4u;
    if (first.y < 0 || last.y >= size.y) rayStatus |= 8u;
#endif
    if (any(lessThan(first, ivec2(0))) || any(greaterThanEqual(last, size))) return false;
    ivec2 lo = first / 32;
    ivec2 hi = last / 32;
    return rayMaskPrefix(hi) - rayMaskPrefix(ivec2(lo.x - 1, hi.y))
        - rayMaskPrefix(ivec2(hi.x, lo.y - 1)) + rayMaskPrefix(lo - 1) == 0.0;
}

vec4 maskedRayTap(vec2 uv) {
    float glow = textureLod(optimumTextures2D[glowParts], uv, 0.0).g;
#ifdef GODRAY_COVERAGE_PROBE
    observeTap(glow);
#endif
    if (glow == 0.0) return vec4(0.0);
    return textureLod(optimumTextures2D[inputTexture], uv, 0.0) * glow;
}

vec4 applyGodRays(in vec2 uv, in vec2 nSunPos, bool masked) {
	// Sample weight. Decays as we radiate outwards.
	float weight = intensity / 23.0 / 1.5;

	int vanillaSamples = int(180 * min(1, intensity * 1.2));
	int samples = min(maxGodRaySamples, vanillaSamples);

	// Short deltas near the sun
	vec2 sdTuv = clampDeltas((nSunPos - uv) * intensity / 200 * direction);

	// Large deltas far away from the sun where precision matters less and where is more important that the ray travels as far as possible
	vec2 ldTuv = clampDeltas((nSunPos - uv) * intensity / 64 * direction);

	vec2 dTuv = sdTuv;

    vec2 end = masked ? rayEnd(uv, sdTuv, ldTuv, samples) : uv;
    if (masked && rayMaskEmpty(uv, end)) {
#ifdef GODRAY_COVERAGE_PROBE
        rayStatus = 1u;
#endif
        return vec4(0.0);
    }

	float glow = masked ? textureLod(optimumTextures2D[glowParts], uv, 0.0).g
        : texture(optimumTextures2D[glowParts], uv).g;
#ifdef GODRAY_COVERAGE_PROBE
    observeTap(glow);
#endif
    vec4 col;
    // The masked path samples finite, nonnegative UNORM scene color.
    if (masked && glow == 0.0)
        col = vec4(0.0);
    else
        col = (masked ? textureLod(optimumTextures2D[inputTexture], uv, 0.0)
            : texture(optimumTextures2D[inputTexture], uv)) * glow;

    vec2 gazeDelta = (uv - outerRing.xy) * outerRing.zw;
    vec2 margin = 2.0 * invFrameSizeIn;
    // Only pair interior taps. The endpoints stay inside the conservative
    // mask rectangle and no tap in this branch needs clamping or wrapping.
    if (masked && dot(gazeDelta, gazeDelta) > 1.0 && samples >= 4 &&
        all(greaterThanEqual(min(uv, end), margin)) &&
        all(lessThanEqual(max(uv, end), 1.0 - margin))) {
        uv += sdTuv;
        col += maskedRayTap(uv) * weight;
        weight *= decay;

        vec2 deltaIncrease = (ldTuv - sdTuv) / float(samples);
        vec2 step = sdTuv;
        int i = 1;
        // Use the decay-weighted position and combined weight of each pair.
        // Keep the first loop tap and last loop tap on the original lattice.
        for (; i + 1 < samples - 1; i += 2) {
            vec2 first = uv + step;
            step += deltaIncrease;
            col += maskedRayTap(first + step * (decay / (1.0 + decay))) * (weight * (1.0 + decay));
            uv = first + step;
            step += deltaIncrease;
            weight *= decay * decay;
        }
        for (; i < samples; ++i) {
            uv += step;
            col += maskedRayTap(uv) * weight;
            step += deltaIncrease;
            weight *= decay;
        }
    } else for (float i=0.0; i < samples; i++) {
		uv.x = clamp(uv.x + dTuv.x, 0, 1);
		uv.y = clamp(uv.y + dTuv.y, 0, 1);
        if (masked) {
            float tapGlow = textureLod(optimumTextures2D[glowParts], uv, 0.0).g;
            if (tapGlow != 0.0)
                col += textureLod(optimumTextures2D[inputTexture], uv, 0.0) * tapGlow * weight;
#ifdef GODRAY_COVERAGE_PROBE
            observeTap(tapGlow);
#endif
        } else
            col += texture(optimumTextures2D[inputTexture], uv) * texture(optimumTextures2D[glowParts], uv).g * weight;
        weight *= decay;

		dTuv = mix(sdTuv, ldTuv, i/samples);
    }

	// Seems to greatly reduce the sun turning into one massive white blob
	col.rgb *= clamp(1 - max((col.r+col.g+col.b)/3 - 0.7, 0), 0, 1);

	col.a = min(1, col.a);

    return col;
}


void main(void) {
	vec2 nSunPos = (clamp(sunPosScreen.xy, -10, 10) + 1) / 2;
	outColor = applyGodRays(texCoord, nSunPos, useRayMask != 0);

	outColor.a=1;
#ifdef GODRAY_COVERAGE_PROBE
    // At most 181 taps per ray, so each pair fits in two bytes.
    coverage = vec4(rayStatus, laneTaps | (zeroLaneTaps << 8),
                    groupTaps | (zeroGroupTaps << 8), 0u);
#endif
}

#endif
