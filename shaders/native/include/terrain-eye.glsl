#if defined(XR_TERRAIN) || defined(XR_OPAQUE)
    if ((gl_InstanceIndex & (1 << gl_ViewIndex)) == 0) {
        gl_Position = vec4(2, 2, 2, 1);
        return;
    }
#endif
    mat4 eyeView = EYE_VALUE(modelViewMatrix, rightView);
    mat4 eyeProjection = EYE_VALUE(projectionMatrix, rightProjection);
