#if defined(XR_TERRAIN) || defined(XR_OPAQUE) || defined(XR_ENTITY)
    mat4 rightView;
    mat4 rightProjection;
    mat4 rightPrevView;
    mat4 rightPrevProjection;
    vec2 rightJitterPx;
#define EYE_VALUE(leftValue, rightValue) (gl_ViewIndex == 0 ? (leftValue) : (rightValue))
#else
#define EYE_VALUE(leftValue, rightValue) (leftValue)
#endif
#define PREVIOUS_CLIP(view, position) EYE_VALUE(prevProjectionMatrix * (view * position), rightPrevProjection * (rightPrevView * position))
