#version 450
#extension GL_EXT_multiview : require
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require
#include "bindings.glsl"
#include "frame.glsl"
#include "specialization.glsl"

layout(push_constant, scalar) uniform OptimumDraw
{
    vec3 meshOffset;
    vec3 meshColor;
};
layout(set = OPTIMUM_SET_STORAGE, binding = OPTIMUM_BINDING_PROGRAM_RECORD, scalar) uniform OptimumProgram
{
    mat4 leftClip;
    mat4 rightClip;
    vec4 stereoRaster;
};

#if defined(OPTIMUM_VERTEX)
layout(location = 0) in vec3 position;
void main() {
    gl_Position = (gl_ViewIndex == 0 ? leftClip : rightClip) * vec4(position + meshOffset, 1.0);
    gl_Position.z = (gl_Position.z + gl_Position.w) * 0.5;
    vec2 size = gl_ViewIndex == 0 ? stereoRaster.xy : stereoRaster.zw;
    gl_Position.xy += (gl_Position.xy + gl_Position.ww) * (size / max(stereoRaster.xy, stereoRaster.zw) - 1.0);
}
#elif defined(OPTIMUM_FRAGMENT)
layout(location = 0) out vec4 outColor;
void main() {
    outColor = vec4(meshColor, 1.0);
}
#endif
