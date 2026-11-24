#version 450
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require
#include "bindings.glsl"

layout(push_constant, scalar) uniform OptimumDraw
{
    OPTIMUM_SAMPLER_SLOT(sampler2D, gPosition);
};

#if defined(OPTIMUM_VERTEX)
void main()
{
    float x = -1.0 + float((gl_VertexIndex & 1) << 2);
    float y = -1.0 + float((gl_VertexIndex & 2) << 1);
    gl_Position = vec4(x, y, 0.5, 1.0);
}
#elif defined(OPTIMUM_FRAGMENT)
layout(location = 0) out float outDepth;
void main()
{
    outDepth = texelFetch(optimumTextures2D[gPosition], ivec2(gl_FragCoord.xy), 0).z;
}
#else
#error Select OPTIMUM_VERTEX or OPTIMUM_FRAGMENT
#endif
