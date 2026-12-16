#define EYE_VALUE(leftValue, rightValue) (gl_ViewIndex == 0 ? (leftValue) : (rightValue))
#define EYE_SIZE EYE_VALUE(stereoRaster.xy, stereoRaster.zw)
// Anchor each active rectangle at the origin of the padded two-layer raster.
#define EYE_REGION(sizes) gl_Position.xy += (gl_Position.xy + gl_Position.ww) * (EYE_VALUE((sizes).xy, (sizes).zw) / max((sizes).xy, (sizes).zw) - 1.0)
