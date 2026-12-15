#version 330 core
// Optimum-derived camera/depth guide; eight-sample transported TAA window.
// Raw cached scene/glow samples live on the fixed output-centre grid.
// Raster depth remains separate guide metadata. No accumulated output is cached.

uniform sampler2D sceneTex;
uniform sampler2D glowTex;
uniform sampler2D depthTex;
uniform sampler2D motionTex;
uniform sampler2D historyDepth;
uniform sampler2D historyCount;
uniform sampler2D oldScene0;
uniform sampler2D oldGlow0;
uniform sampler2D oldScene1;
uniform sampler2D oldGlow1;
uniform sampler2D oldScene2;
uniform sampler2D oldGlow2;
uniform sampler2D checkScene0;
uniform sampler2D checkScene1;
uniform sampler2D checkScene2;
uniform sampler2D checkScene3;

uniform vec2 renderSize;
uniform vec2 jitterPx;
uniform vec2 prevJitterPx;
uniform mat4 invViewProjJittered;
uniform mat4 prevViewProj;
uniform mat4 viewMatrix;
uniform vec3 cameraDelta;
uniform int resetHistory;
uniform int stage;

in vec2 texCoord;

layout(location = 0) out vec4 out0;
layout(location = 1) out vec4 out1;
layout(location = 2) out vec4 out2;
layout(location = 3) out vec4 out3;
layout(location = 4) out vec4 out4;
layout(location = 5) out vec4 out5;
layout(location = 6) out vec4 out6;
layout(location = 7) out vec4 out7;

// Reconstruct an unjittered output centre without relying on Primary's sampler.
// Positive bilinear weights preserve unit mass and the fractional sample centre.
vec4 sampleCurrent(sampler2D tex, vec2 outputCentre) {
	vec2 source = outputCentre + jitterPx - 0.5;
	ivec2 base = ivec2(floor(source));
	vec2 f = fract(source);
	ivec2 maximum = ivec2(renderSize) - ivec2(1);
	vec4 c00 = texelFetch(tex, clamp(base, ivec2(0), maximum), 0);
	vec4 c10 = texelFetch(tex, clamp(base + ivec2(1, 0), ivec2(0), maximum), 0);
	vec4 c01 = texelFetch(tex, clamp(base + ivec2(0, 1), ivec2(0), maximum), 0);
	vec4 c11 = texelFetch(tex, clamp(base + ivec2(1, 1), ivec2(0), maximum), 0);
	return mix(mix(c00, c10, f.x), mix(c01, c11, f.x), f.y);
}

bool finiteFloat(float value) { return !isnan(value) && !isinf(value); }
bool finiteVector(vec4 value) { return !any(isnan(value)) && !any(isinf(value)); }

vec4 catmullWeights(float f) {
	return vec4(f * (-0.5 + f * (1.0 - 0.5 * f)),
	            1.0 + f * f * (-2.5 + 1.5 * f),
	            f * (0.5 + f * (2.0 - 1.5 * f)),
	            f * f * (-0.5 + 0.5 * f));
}

// Metadata describes which individual ages exist at each previous-grid texel.
// Malformed metadata is unavailable, never a source of a fabricated high count.
int availableCount(sampler2D counts, ivec2 pixel) {
	float value = texelFetch(counts, pixel, 0).r;
	if (!finiteFloat(value) || value < 0.0 || value > 7.0 || floor(value) != value) return 0;
	return int(value);
}

vec4 bilinearWeights(vec2 f) {
	return vec4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y),
	            (1.0 - f.x) * f.y, f.x * f.y);
}

ivec2 bilinearPixel(ivec2 base, int corner) {
	return clamp(base + ivec2(corner % 2, corner / 2),
	             ivec2(0), ivec2(renderSize) - ivec2(1));
}

struct SceneFootprint {
	ivec2 base;
	vec4 wx, wy, weights;
	ivec4 counts;
	int complete;
};

// Rescale surviving positive weights before summing, without an epsilon cutoff.
bool samplePartialBilinear(sampler2D tex, SceneFootprint footprint, int age, out vec4 value) {
	vec4 weights = footprint.weights;
	float maximumWeight = 0.0;
	for (int i = 0; i < 4; i++) {
		if (weights[i] > 0.0 && footprint.counts[i] > age)
			maximumWeight = max(maximumWeight, weights[i]);
		else
			weights[i] = 0.0;
	}
	value = vec4(0.0);
	if (maximumWeight <= 0.0) return false;
	float mass = 0.0;
	for (int i = 0; i < 4; i++) {
		if (weights[i] <= 0.0) continue;
		float weight = weights[i] / maximumWeight;
		vec4 tap = texelFetch(tex, bilinearPixel(footprint.base, i), 0);
		if (!finiteVector(tap)) return false;
		value += tap * weight;
		mass += weight;
	}
	if (mass <= 0.0) return false;
	value /= mass;
	return finiteVector(value);
}

// All scene ages share a footprint. Its minimum count is the number of ages
// for which the entire nonzero signed kernel is available.
void completeSceneFootprint(sampler2D counts, vec2 f, inout SceneFootprint footprint) {
	footprint.wx = catmullWeights(f.x);
	footprint.wy = catmullWeights(f.y);
	ivec2 maximum = ivec2(renderSize) - ivec2(1);
	footprint.complete = 7;
	for (int y = 0; y < 4; y++)
	for (int x = 0; x < 4; x++) {
		if (footprint.wx[x] * footprint.wy[y] == 0.0) continue;
		ivec2 pixel = clamp(footprint.base + ivec2(x - 1, y - 1), ivec2(0), maximum);
		footprint.complete = min(footprint.complete, availableCount(counts, pixel));
	}
}

bool sampleSceneHistory(sampler2D tex, SceneFootprint footprint, int age, out vec4 value) {
	if (age >= footprint.complete) return samplePartialBilinear(tex, footprint, age, value);
	ivec2 maximum = ivec2(renderSize) - ivec2(1);
	value = vec4(0.0);
	for (int y = 0; y < 4; y++)
	for (int x = 0; x < 4; x++) {
		float weight = footprint.wx[x] * footprint.wy[y];
		if (weight == 0.0) continue;
		ivec2 pixel = clamp(footprint.base + ivec2(x - 1, y - 1), ivec2(0), maximum);
		vec4 tap = texelFetch(tex, pixel, 0);
		if (!finiteVector(tap)) return false;
		value += tap * weight;
	}
	value = max(value, vec4(0.0));
	return finiteVector(value);
}

// Glow uses explicit positive support too, so unavailable age values are never
// read by an opaque hardware bilinear fetch.
// Nested per-texel counts make this maximum the longest contiguous prefix with
// strictly positive bilinear support. Outer Catmull lobes cannot erase it.
int historyPrefix(sampler2D counts, vec2 position, vec2 f, inout SceneFootprint footprint) {
	footprint.base = ivec2(floor(position));
	footprint.weights = bilinearWeights(f);
	int count = 0;
	for (int i = 0; i < 4; i++) {
		footprint.counts[i] = footprint.weights[i] > 0.0 ? availableCount(counts, bilinearPixel(footprint.base, i)) : 0;
		count = max(count, footprint.counts[i]);
	}
	return count;
}

struct HistoryGuide {
	ivec2 pixel;
	vec2 historyUv;
	float linearDepth;
	float reactive;
	int nOld;
	bool sparseDepthMismatch;
};

// Keep the existing nearest-depth dilation and written/camera motion contract.
// Resolved colors use fixed output centres; depth metadata uses its raster grid.
HistoryGuide buildGuide(sampler2D currentDepth, sampler2D currentMotion,
                        sampler2D oldDepth, sampler2D oldCount, out SceneFootprint footprint) {
	HistoryGuide guide;
	guide.pixel = ivec2(clamp(texCoord * renderSize, vec2(0.0), renderSize - 1.0));
	guide.historyUv = (vec2(guide.pixel) + 0.5) / renderSize;
	guide.linearDepth = 0.0;
	guide.reactive = 0.0;
	guide.nOld = 0;
	guide.sparseDepthMismatch = false;
	vec2 invSize = 1.0 / renderSize;
	vec2 centre = vec2(guide.pixel) + 0.5;
	float centreDepth = texelFetch(currentDepth, guide.pixel, 0).r;
	if (!finiteFloat(centreDepth)) return guide;
	float closestDepth = centreDepth, farthestDepth = 0.0;
	ivec2 closestPixel = guide.pixel;
	float neighbourhoodDepth[9];
	for (int y = -1; y <= 1; y++)
	for (int x = -1; x <= 1; x++) {
		ivec2 p = clamp(guide.pixel + ivec2(x, y), ivec2(0), ivec2(renderSize) - 1);
		float depth = texelFetch(currentDepth, p, 0).r;
		if (!finiteFloat(depth)) return guide;
		neighbourhoodDepth[(y + 1) * 3 + x + 1] = depth;
		if (depth < closestDepth) { closestDepth = depth; closestPixel = p; }
		farthestDepth = max(farthestDepth, depth);
	}
	vec2 ndc = centre * invSize * 2.0 - 1.0;
	vec4 worldH = invViewProjJittered * vec4(ndc, centreDepth * 2.0 - 1.0, 1.0);
	vec3 world = worldH.xyz / max(abs(worldH.w), 1e-6) * sign(worldH.w);
	guide.linearDepth = -(viewMatrix * vec4(world, 1.0)).z;
	if (!finiteFloat(guide.linearDepth)) { guide.linearDepth = 0.0; return guide; }
	vec2 closestCentre = vec2(closestPixel) + 0.5;
	vec2 closestNdc = closestCentre * invSize * 2.0 - 1.0;
	vec4 closestH = invViewProjJittered * vec4(closestNdc, closestDepth * 2.0 - 1.0, 1.0);
	vec3 closestWorld = closestH.xyz / max(abs(closestH.w), 1e-6) * sign(closestH.w);
	float closestLinearDepth = -(viewMatrix * vec4(closestWorld, 1.0)).z;
	vec4 motion = texelFetch(currentMotion, closestPixel, 0);
	if (!finiteVector(motion) || !finiteFloat(closestLinearDepth)) return guide;
	guide.reactive = clamp(motion.b, 0.0, 1.0);
	vec2 currentUnjittered = closestCentre - jitterPx;
	vec2 mv;
	bool written = motion.a > 0.0 &&
		abs(motion.a - closestDepth) <= max(2e-4, 8e-4 * closestDepth);
	if (written) {
		mv = motion.rg;
	} else {
		bool sky = closestDepth >= 0.999999;
		vec4 nearH = invViewProjJittered * vec4(closestNdc, -1.0, 1.0);
		vec3 skyDirection = closestH.xyz * nearH.w - nearH.xyz * closestH.w;
		if ((closestH.w < 0.0) != (nearH.w < 0.0)) skyDirection = -skyDirection;
		vec4 prevClip = sky ? prevViewProj * vec4(skyDirection, 0.0)
		                   : prevViewProj * vec4(closestWorld + cameraDelta, 1.0);
		if (!finiteVector(prevClip) || prevClip.w <= 1e-6) return guide;
		vec2 prevPixel = (prevClip.xy / prevClip.w * 0.5 + 0.5) * renderSize;
		mv = prevPixel - currentUnjittered;
	}
	guide.historyUv = (centre + mv) * invSize;
	vec2 depthUv = (currentUnjittered + mv + prevJitterPx) * invSize;
	if (!finiteVector(vec4(guide.historyUv, depthUv)) || resetHistory != 0 ||
	    any(lessThan(guide.historyUv, vec2(0.0))) ||
	    any(greaterThan(guide.historyUv, vec2(1.0)))) return guide;
	vec2 position = guide.historyUv * renderSize - 0.5;
	vec2 f = fract(position);
	int count = historyPrefix(oldCount, position, f, footprint);
	if (count == 0) return guide; // No reads of fresh or unavailable old samples.
	float historyNearest = texture(oldDepth, depthUv).r;
	if (!finiteFloat(historyNearest)) return guide;
	for (int y = -1; y <= 1; y++)
	for (int x = -1; x <= 1; x++) {
		float depth = texture(oldDepth, depthUv + vec2(x, y) * invSize).r;
		if (finiteFloat(depth)) historyNearest = min(historyNearest, depth);
	}
	int nearDepthTaps = 0;
	for (int i = 0; i < 9; i++)
		if (abs(neighbourhoodDepth[i] - closestDepth) <= 2e-4) nearDepthTaps++;
	bool distantDepthEdge = closestLinearDepth > 20.0 &&
		farthestDepth - closestDepth > 2e-4 && nearDepthTaps <= 2;
	bool depthMismatch = abs(historyNearest - closestLinearDepth) >
		0.5 + 0.08 * closestLinearDepth;
	if (depthMismatch && !distantDepthEdge) return guide;
	guide.sparseDepthMismatch = depthMismatch;
	completeSceneFootprint(oldCount, f, footprint);
	guide.nOld = count;
	return guide;
}

bool sceneAgesFinite(int count, ivec2 pixel, SceneFootprint footprint, out vec4 c0, out vec4 c1, out vec4 c2) {
	c0 = c1 = c2 = vec4(0.0);
	vec4 value;
	if ((stage & 1) == 0) {
		if (count > 0 && !sampleSceneHistory(oldScene0, footprint, 0, c0)) return false;
		if (count > 1 && !sampleSceneHistory(oldScene1, footprint, 1, c1)) return false;
		if (count > 2 && !sampleSceneHistory(oldScene2, footprint, 2, c2)) return false;
		// HIGH validates all ages and publishes the count before either resolve.
		return true;
	} else {
		if (stage == 3) {
			// checkScene0 points at this frame's low-pass validity image.
			if (texelFetch(checkScene0, pixel, 0).r < 0.5) return false;
		} else {
			if (count > 0 && !sampleSceneHistory(checkScene0, footprint, 0, value)) return false;
			if (count > 1 && !sampleSceneHistory(checkScene1, footprint, 1, value)) return false;
			if (count > 2 && !sampleSceneHistory(checkScene2, footprint, 2, value)) return false;
		}
		if (count > 3 && !sampleSceneHistory(oldScene0, footprint, 3, c0)) return false;
		if (count > 4 && !sampleSceneHistory(oldScene1, footprint, 4, c1)) return false;
		if (count > 5 && !sampleSceneHistory(oldScene2, footprint, 5, c2)) return false;
	}
	if (count > 6 && !sampleSceneHistory(checkScene3, footprint, 6, value)) return false;
	return true;
}

void main() {
	SceneFootprint footprint;
	HistoryGuide guide = buildGuide(depthTex, motionTex, historyDepth, historyCount, footprint);
	vec2 centre = vec2(guide.pixel) + 0.5;
	vec4 currentScene = max(sampleCurrent(sceneTex, centre), vec4(0.0));
	vec4 currentGlow = sampleCurrent(glowTex, centre);
	int count = guide.nOld;
	vec4 c0 = currentScene, c1 = currentScene, c2 = currentScene;
	// LOW checks its transported ages; HIGH validates all ages and publishes
	// their shared validity count. Keep local values without sampling them twice.
	// RGBA8 glow is finite by format; unavailable ages are never sampled.
	if (count > 0 && !sceneAgesFinite(count, guide.pixel, footprint, c0, c1, c2)) count = 0;
	int firstOld = (stage & 1) == 0 ? 0 : 3;
	if (count <= firstOld) c0 = currentScene;
	if (count <= firstOld + 1) c1 = currentScene;
	if (count <= firstOld + 2) c2 = currentScene;
	vec4 g0 = currentGlow, g1 = currentGlow, g2 = currentGlow;
	if (count > firstOld) samplePartialBilinear(oldGlow0, footprint, firstOld, g0);
	if (count > firstOld + 1) samplePartialBilinear(oldGlow1, footprint, firstOld + 1, g1);
	if (count > firstOld + 2) samplePartialBilinear(oldGlow2, footprint, firstOld + 2, g2);
	// Store individual samples only. Initialize every unused age to current.
	if ((stage & 1) == 0) {
		out0 = currentScene; out1 = stage == 2 ? vec4(count > 0 ? 1.0 : 0.0) : currentGlow;
		out2 = c0; out3 = g0; out4 = c1; out5 = g1; out6 = c2; out7 = g2;
	} else {
		out0 = c0; out1 = g0; out2 = c1; out3 = g1; out4 = c2; out5 = g2;
		out6 = vec4(float(min(count + 1, 7)), 0.0, 0.0, 1.0);
		out7 = stage == 3 ? currentGlow : vec4(0.0);
	}
}
