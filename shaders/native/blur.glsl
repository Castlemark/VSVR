#version 450
#if defined(OPTIMUM_VERTEX)
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require
// Native port of blur.vsh (docs/vulkan.md).
#include "bindings.glsl"
#include "frame.glsl"
#include "specialization.glsl"
#elif defined(OPTIMUM_FRAGMENT)
#extension GL_EXT_scalar_block_layout : require
#extension GL_GOOGLE_include_directive : require
// Native port of blur.fsh (docs/vulkan.md).
#include "bindings.glsl"
#include "frame.glsl"
#include "specialization.glsl"
#else
#error Select OPTIMUM_VERTEX or OPTIMUM_FRAGMENT
#endif

// Program interface of blur (docs/vulkan.md). A fullscreen pass: one draw per
// Use(), so the push block holds only the sampler slot and blur.vsh's two uniforms are the record.
//
// blur.fsh also declares an input named frameSize that no vertex stage writes and nothing reads. The
// record's frameSize is a global name in both stages, so that input would redeclare it: the fragment stage
// drops it (docs/vulkan.md, "Family post").
layout(push_constant, scalar) uniform OptimumDraw
{
    OPTIMUM_SAMPLER_SLOT(sampler2D, inputTexture);
};

layout(set = OPTIMUM_SET_STORAGE, binding = OPTIMUM_BINDING_PROGRAM_RECORD, scalar) uniform OptimumProgram
{
    vec2 frameSize;
    int isVertical;
};

#if defined(OPTIMUM_VERTEX)


layout(location = 0) out vec2 texCoord;

void main(void)
{
	float x = -1.0 + float((gl_VertexIndex & 1) << 2);
    float y = -1.0 + float((gl_VertexIndex & 2) << 1);
    gl_Position = vec4(x, y, 0, 1);
    texCoord = vec2((x+1.0) * 0.5, (y + 1.0) * 0.5);

    // GL clip depth [-w, w] to Vulkan's [0, w]: the statement ShaderRewriter appends to every GLSL 330 vertex stage.
    gl_Position.z = (gl_Position.z + gl_Position.w) * 0.5;
}

#elif defined(OPTIMUM_FRAGMENT)


// blur.fsh's `in vec2 frameSize;` is dropped: see blur.interface.glsl.
layout(location = 0) in vec2 texCoord;

layout(location = 0) out vec4 outColor;

// http://dev.theomader.com/gaussian-kernel-calculator/
const float w[10] = float[](0.152663, 0.141908, 0.113978, 0.0791, 0.047431,
                            0.024574, 0.011001, 0.004255, 0.001422, 0.0);

vec4 pairAt(sampler2D image, vec2 offset) {
    return textureLod(image, texCoord - offset, 0.0) + textureLod(image, texCoord + offset, 0.0);
}

vec4 blur(sampler2D image) {
    int axis = isVertical == 1 ? 1 : 0;
    vec2 stepUV = (axis == 1 ? vec2(0, 1) : vec2(1, 0)) / frameSize;
    float full = frameSize[axis];
    float source = float(textureSize(image, 0)[axis]);
    float target = round(1.0 / fwidth(texCoord[axis]));
    vec4 center = textureLod(image, texCoord, 0.0);
    // Horizontal downsampling centers lie between two source texels. On the
    // first pass expand those half taps into texel weights before folding.
    if (source == full && source == 2.0 * target) {
        vec4 result = center * (w[0] + w[1]);
        for (int i = 1; i <= 7; i += 2) {
            float a = (w[i] + w[i+1]) * 0.5, b = (w[i+1] + w[i+2]) * 0.5;
            result += pairAt(image, stepUV * (float(i) + 0.5 + b / (a+b))) * (a+b);
        }
        return result;
    }
    vec4 result = center * w[0];
    // At half and quarter scale both points of each pair are on one
    // linear segment. Rounded extents can straddle a knot; keep all taps.
    if ((source == target && (source == full || 2.0*source == full || 4.0*source == full)) ||
        (source == 2.0*target && 2.0*source == full)) {
        for (int i = 1; i <= 7; i += 2) {
            float weight = w[i] + w[i+1];
            result += pairAt(image, stepUV * (float(i) + w[i+1] / weight)) * weight;
        }
    } else {
        for (int i = 1; i <= 8; ++i) result += pairAt(image, stepUV * float(i)) * w[i];
    }
    return result;
}

void main() {
    outColor = blur(optimumTextures2D[inputTexture]);
}

#endif
