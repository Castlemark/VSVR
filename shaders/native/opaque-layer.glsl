#version 450
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require
#include "bindings.glsl"
#include "frame.glsl"
#include "specialization.glsl"
layout(push_constant, scalar) uniform OptimumDraw {
    OPTIMUM_SAMPLER_SLOT(sampler2DArray, color0);
    OPTIMUM_SAMPLER_SLOT(sampler2DArray, color1);
    OPTIMUM_SAMPLER_SLOT(sampler2DArray, color2);
    OPTIMUM_SAMPLER_SLOT(sampler2DArray, color3);
    OPTIMUM_SAMPLER_SLOT(sampler2DArray, color4);
    OPTIMUM_SAMPLER_SLOT(sampler2DArray, eyeDepth);
    int eyeLayer;
};
#if defined(OPTIMUM_VERTEX)
void main() {
    vec2 uv = vec2((gl_VertexIndex & 1) << 1, gl_VertexIndex & 2);
    gl_Position = vec4(uv * 2 - 1, 0.5, 1);
}
#elif defined(OPTIMUM_FRAGMENT)
layout(location=0) out vec4 c0;
layout(location=1) out vec4 c1;
layout(location=2) out vec4 c2;
layout(location=3) out vec4 c3;
layout(location=4) out vec4 c4;
void main() {
    ivec3 pixel = ivec3(ivec2(gl_FragCoord.xy), eyeLayer);
    gl_FragDepth = texelFetch(optimumTextures2DArray[eyeDepth], pixel, 0).r;
    if (gl_FragDepth >= 1.0) discard;
    c0 = texelFetch(optimumTextures2DArray[color0], pixel, 0);
    c1 = texelFetch(optimumTextures2DArray[color1], pixel, 0);
    c2 = texelFetch(optimumTextures2DArray[color2], pixel, 0);
    c3 = texelFetch(optimumTextures2DArray[color3], pixel, 0);
    c4 = texelFetch(optimumTextures2DArray[color4], pixel, 0);
}
#endif
