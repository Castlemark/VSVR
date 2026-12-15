#version 450
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require
#include "bindings.glsl"
#include "frame.glsl"
#include "specialization.glsl"

layout(push_constant, scalar) uniform OptimumDraw {
    OPTIMUM_SAMPLER_SLOT(sampler2D, sceneTex);
    OPTIMUM_SAMPLER_SLOT(sampler2D, glowTex);
    OPTIMUM_SAMPLER_SLOT(sampler2D, historyScene);
    OPTIMUM_SAMPLER_SLOT(sampler2D, historyGlow);
    OPTIMUM_SAMPLER_SLOT(sampler2D, depthTex);
    OPTIMUM_SAMPLER_SLOT(sampler2D, motionTex);
    OPTIMUM_SAMPLER_SLOT(sampler2D, historyDepth);
};

layout(set = OPTIMUM_SET_STORAGE, binding = OPTIMUM_BINDING_PROGRAM_RECORD, scalar) uniform OptimumProgram {
    vec2 renderSize;
    vec2 jitterPx;
    vec2 prevJitterPx;
    mat4 invViewProjJittered;
    mat4 prevViewProj;
    mat4 viewMatrix;
    vec3 cameraDelta;
    int resetHistory;
};

#if defined(OPTIMUM_VERTEX)
layout(location = 0) out vec2 texCoord;
void main() {
    texCoord = vec2((gl_VertexIndex & 1) << 1, gl_VertexIndex & 2);
    gl_Position = vec4(texCoord * 2.0 - 1.0, 0.5, 1.0);
}
#elif defined(OPTIMUM_FRAGMENT)
layout(location = 0) in vec2 texCoord;
#include "taa-eye.glsl"
void main() {
    resolveEye(optimumTextures2D[sceneTex], optimumTextures2D[glowTex],
        optimumTextures2D[historyScene], optimumTextures2D[historyGlow],
        optimumTextures2D[depthTex], optimumTextures2D[motionTex], optimumTextures2D[historyDepth]);
}
#endif
