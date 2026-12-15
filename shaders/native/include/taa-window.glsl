// Desktop history ages and reconstruction weights shared by transport and resolve.
bool finiteFloat(float value) { return !isnan(value) && !isinf(value); }
bool finiteVector(vec4 value) { return !any(isnan(value)) && !any(isinf(value)); }

vec4 catmullWeights(float f) {
	return vec4(f * (-0.5 + f * (1.0 - 0.5 * f)),
	            1.0 + f * f * (-2.5 + 1.5 * f),
	            f * (0.5 + f * (2.0 - 1.5 * f)),
	            f * f * (-0.5 + 0.5 * f));
}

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
