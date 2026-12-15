// Optimum-derived motion/depth guide for the fixed-center stereo accumulator.
layout(location = 0) out vec4 outColor;
layout(location = 1) out vec4 outGlow;
layout(location = 2) out vec4 outDepth;

bool finiteFloat(float v) { return !isnan(v) && !isinf(v); }
bool finiteVector(vec4 v) { return !any(isnan(v)) && !any(isinf(v)); }

// Gather returns w,z on the first row and x,y on the next. Both depth samplers clamp.
void depthGrid(sampler2D image, vec2 pixel, out float grid[9]) {
    vec2 inv = 1.0 / vec2(textureSize(image, 0));
    vec4 a = textureGather(image, pixel * inv);
    vec4 b = textureGather(image, (pixel + vec2(1, 0)) * inv);
    vec4 c = textureGather(image, (pixel + vec2(0, 1)) * inv);
    vec4 d = textureGather(image, (pixel + 1.0) * inv);
    grid[0] = a.w; grid[1] = a.z; grid[2] = b.z;
    grid[3] = a.x; grid[4] = a.y; grid[5] = b.y;
    grid[6] = c.x; grid[7] = c.y; grid[8] = d.y;
}

vec3 unproject(vec4 h) {
    return h.xyz / max(abs(h.w), 1e-6) * sign(h.w);
}

vec4 currentSample(sampler2D image, ivec2 base, vec2 f, out vec4 lo, out vec4 hi) {
    ivec2 limit = textureSize(image, 0) - 1;
    ivec2 p = clamp(base, ivec2(0), limit);
    ivec2 q = clamp(base + 1, ivec2(0), limit);
    vec4 a = texelFetch(image, p, 0);
    vec4 b = texelFetch(image, ivec2(q.x, p.y), 0);
    vec4 c = texelFetch(image, ivec2(p.x, q.y), 0);
    vec4 d = texelFetch(image, q, 0);
    lo = min(min(a, b), min(c, d));
    hi = max(max(a, b), max(c, d));
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

vec4 catmullWeights(float f) {
    return vec4(f * (-0.5 + f * (1.0 - 0.5 * f)),
                1.0 + f * f * (-2.5 + 1.5 * f),
                f * (0.5 + f * (2.0 - 1.5 * f)),
                f * f * (-0.5 + 0.5 * f));
}

vec4 filteredHistory(sampler2D image, vec2 uv, bool lowContrast) {
    vec2 p = uv * renderSize - 0.5;
    vec2 base = floor(p) + 0.5;
    vec4 x = catmullWeights(fract(p.x)), y = catmullWeights(fract(p.y));
    vec3 wx = vec3(x.x, x.y + x.z, x.w), wy = vec3(y.x, y.y + y.z, y.w);
    vec3 sx = (base.x + vec3(-1.0, x.z / wx.y, 2.0)) / renderSize.x;
    vec3 sy = (base.y + vec3(-1.0, y.z / wy.y, 2.0)) / renderSize.y;
    vec4 sum = textureLod(image, vec2(sx.y, sy.y), 0.0) * (wx.y * wy.y)
             + textureLod(image, vec2(sx.x, sy.y), 0.0) * (wx.x * wy.y)
             + textureLod(image, vec2(sx.z, sy.y), 0.0) * (wx.z * wy.y)
             + textureLod(image, vec2(sx.y, sy.x), 0.0) * (wx.y * wy.x)
             + textureLod(image, vec2(sx.y, sy.z), 0.0) * (wx.y * wy.z);
    // Removing the four outer products changes the DC gain. Preserve constant colors.
    if (lowContrast) return sum / (1.0 - (wx.x + wx.z) * (wy.x + wy.z));
    return sum + textureLod(image, vec2(sx.x, sy.x), 0.0) * (wx.x * wy.x)
               + textureLod(image, vec2(sx.z, sy.x), 0.0) * (wx.z * wy.x)
               + textureLod(image, vec2(sx.x, sy.z), 0.0) * (wx.x * wy.z)
               + textureLod(image, vec2(sx.z, sy.z), 0.0) * (wx.z * wy.z);
}

void resolveEye(sampler2D scene, sampler2D glow, sampler2D priorScene, sampler2D priorGlow,
                sampler2D depth, sampler2D motionImage, sampler2D priorDepth) {
    // renderSize is the history/output grid. Motion and jitter are in raster
    // pixels; preserve the fractional location of each output sample there.
    vec2 raster = vec2(textureSize(scene, 0));
    vec2 outputCenter = floor(texCoord * renderSize) + 0.5;
    vec2 center = outputCenter * (raster / renderSize);
    ivec2 pixel = ivec2(clamp(center, vec2(0), raster - 1.0));
    vec2 offset = center - (vec2(pixel) + 0.5) + jitterPx;
    ivec2 base = pixel + ivec2(floor(offset));
    vec4 lo, hi, glowLo, glowHi;
    outColor = currentSample(scene, base, fract(offset), lo, hi);
    outGlow = currentSample(glow, base, fract(offset), glowLo, glowHi);
    outDepth = vec4(0);
    float grid[9];
    depthGrid(depth, vec2(pixel), grid);
    float closest = grid[4], farthest = 0.0;
    int selected = 4;
    for (int i = 0; i < 9; ++i) {
        if (!finiteFloat(grid[i])) return;
        if (grid[i] < closest) { closest = grid[i]; selected = i; }
        farthest = max(farthest, grid[i]);
    }
    vec2 ndc = (vec2(pixel) + 0.5) / raster * 2.0 - 1.0;
    vec4 h = invViewProjJittered * vec4(ndc, grid[4] * 2.0 - 1.0, 1.0);
    vec3 world = unproject(h);
    float linearDepth = -(viewMatrix * vec4(world, 1.0)).z;
    if (!finiteFloat(linearDepth)) return;
    outDepth = vec4(linearDepth);
    bool needColor = any(notEqual(lo, hi)), needGlow = any(notEqual(glowLo, glowHi));
    if (resetHistory != 0 || (!needColor && !needGlow)) return;

    ivec2 chosen = clamp(pixel + ivec2(selected % 3, selected / 3) - 1, ivec2(0), ivec2(raster) - 1);
    vec4 motion = texelFetch(motionImage, chosen, 0);
    if (!finiteVector(motion) || motion.b >= 1.0) return;
    if (selected != 4) {
        ndc = (vec2(chosen) + 0.5) / raster * 2.0 - 1.0;
        h = invViewProjJittered * vec4(ndc, closest * 2.0 - 1.0, 1.0);
        world = unproject(h);
        linearDepth = -(viewMatrix * vec4(world, 1.0)).z;
        if (!finiteFloat(linearDepth)) return;
    }
    vec2 unjittered = vec2(chosen) + 0.5 - jitterPx;
    vec2 mv = motion.rg;
    if (!(motion.a > 0.0 && abs(motion.a - closest) <= max(2e-4, 8e-4 * closest))) {
        vec4 previous;
        if (closest >= 0.999999) {
            vec4 nearH = invViewProjJittered * vec4(ndc, -1.0, 1.0);
            vec3 dir = h.xyz * nearH.w - nearH.xyz * h.w;
            if ((h.w < 0.0) != (nearH.w < 0.0)) dir = -dir;
            previous = prevViewProj * vec4(dir, 0.0);
        } else previous = prevViewProj * vec4(world + cameraDelta, 1.0);
        if (!finiteVector(previous) || previous.w <= 1e-6) return;
        mv = (previous.xy / previous.w * 0.5 + 0.5) * raster - unjittered;
    }
    vec2 uv = (center + mv) / raster;
    vec2 priorPixel = (unjittered + mv + prevJitterPx) * (renderSize / raster);
    if (!finiteVector(vec4(uv, priorPixel)) || any(lessThan(uv, vec2(0))) ||
        any(greaterThan(uv, vec2(1)))) return;
    float old[9];
    depthGrid(priorDepth, floor(priorPixel), old);
    float nearest = old[4];
    if (!finiteFloat(nearest)) return;
    for (int i = 0; i < 9; ++i)
        if (finiteFloat(old[i])) nearest = min(nearest, old[i]);
    if (abs(nearest - linearDepth) > 0.5 + 0.08 * linearDepth) {
        if (linearDepth <= 20.0 || farthest - closest <= 2e-4) return;
        int taps = 0;
        for (int i = 0; i < 9; ++i)
            if (abs(grid[i] - closest) <= 2e-4) ++taps;
        if (taps > 2) return;
        needGlow = false;
    }
    float weight = 0.875 * (1.0 - max(0.0, motion.b));
    if (needColor) {
        vec4 prior = filteredHistory(priorScene, uv, all(lessThanEqual(hi - lo, vec4(8.0 / 255.0))));
        if (!finiteVector(prior)) return;
        outColor = mix(outColor, clamp(prior, lo, hi), weight);
    }
    if (needGlow)
        outGlow = mix(outGlow, clamp(textureLod(priorGlow, uv, 0.0), glowLo, glowHi), weight);
}
