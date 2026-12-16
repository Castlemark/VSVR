// Native port of the game include underwatereffects.fsh (docs/vulkan.md).
// optimum-port-of: underwatereffects.fsh
// optimum-port: verbatim
// optimum-frame-owner: underwatereffects.fsh
// optimum-frame-texture: sampler2D liquidDepth
// optimum-program-uniform: vec2 frameSize
//
// Loose uniforms: the members this file owns read the FrameGlobals block (frame.glsl), frame
// textures come from bindings.glsl, and every optimum-program-uniform above is declared by the
// including program (push block, record, or the frame block when it includes that name's owner).

#ifndef OPTIMUM_INCLUDE_UNDERWATEREFFECTS_GLSL
#define OPTIMUM_INCLUDE_UNDERWATEREFFECTS_GLSL

#include "bindings.glsl"
#define OPTIMUM_FRAME_OWNER_UNDERWATEREFFECTS_FSH
#include "frame.glsl"
#include "fogandlight.frag.glsl"

#ifdef EYE_SIZE
#define LIQUID_RASTER EYE_SIZE
#else
#define LIQUID_RASTER frameSize.xy
#endif

float getSkyMurkiness(sampler2D eyeLiquidDepth) {
	if (cameraUnderwater > 0.7) {
		return 0.0;
	}

	// Smoother ocean edge
	float ldepth1 = linearDepth(texture(eyeLiquidDepth, gl_FragCoord.xy/LIQUID_RASTER).r);
	float ldepth2 = linearDepth(texture(eyeLiquidDepth, (gl_FragCoord.xy + vec2(0,3))/LIQUID_RASTER).r);
	float ldepth3 = linearDepth(texture(eyeLiquidDepth, (gl_FragCoord.xy + vec2(0,6))/LIQUID_RASTER).r);

	return 1-(ldepth1+ldepth2+ldepth3)/3.0;
}

float getSkyMurkiness() {
#if defined(XR_BACKGROUND) || defined(XR_STANDARD)
	if (gl_ViewIndex != 0) return getSkyMurkiness(optimumTextures2D[rightLiquidDepth]);
#endif
	return getSkyMurkiness(liquidDepth);
}

float getUnderwaterMurkiness(sampler2D eyeLiquidDepth) {
	if (cameraUnderwater > 0.7) {
		return 0.0;
	}

	// We render the liquid depth z-buffer at 1/4th the resolution. This seems to cause black lines near the shore line
	// when there is strong fog. Probably because of the harsh transition of fog level above vs below water
	// Seems to be fixable by either doing full resolution render or doing a second sample. Pretty sure 2 texture reads on a tiny texture is way faster
	// so lets do that.
	float ldepth = linearDepth(
		max(
			texture(eyeLiquidDepth, gl_FragCoord.xy/LIQUID_RASTER).r,
			texture(eyeLiquidDepth, (gl_FragCoord.xy + vec2(0,3))/LIQUID_RASTER).r
		)
	);

	float fdepth = linearDepth(gl_FragCoord.z);
	return clamp(max(0.0, fdepth - ldepth)*350.0, 0.0, 1.0);
}

float getUnderwaterMurkiness() {
#if defined(XR_ENTITY) || defined(XR_STANDARD)
	if (gl_ViewIndex != 0) return getUnderwaterMurkiness(optimumTextures2D[rightLiquidDepth]);
#endif
	return getUnderwaterMurkiness(liquidDepth);
}

vec3 applyUnderwaterEffects(vec3 color, float murkiness) {
	return mix(color.rgb, waterMurkColor.rgb * 0.4, murkiness);
}

#endif
