#if defined(XR_TERRAIN) || defined(XR_OPAQUE) || defined(XR_ENTITY) || defined(XR_BACKGROUND) || defined(XR_STANDARD)
    mat4 rightView;
    mat4 rightProjection;
    vec4 stereoRaster;
#ifndef XR_BACKGROUND
    mat4 rightPrevView;
    mat4 rightPrevProjection;
    vec2 rightJitterPx;
#endif
#define EYE_VALUE(leftValue, rightValue) (gl_ViewIndex == 0 ? (leftValue) : (rightValue))
#define EYE_SIZE EYE_VALUE(stereoRaster.xy, stereoRaster.zw)
#define EYE_REGION(sizes) gl_Position.xy += (gl_Position.xy + gl_Position.ww) * (EYE_VALUE((sizes).xy, (sizes).zw) / max((sizes).xy, (sizes).zw) - 1.0)
#else
#define EYE_VALUE(leftValue, rightValue) (leftValue)
#define EYE_REGION(sizes)
#endif
#define PREVIOUS_CLIP(view, position) EYE_VALUE(prevProjectionMatrix * (view * position), rightPrevProjection * (rightPrevView * position))
