#ifdef XR_TERRAIN
    if ((gl_InstanceIndex & (1 << gl_ViewIndex)) == 0) {
        gl_Position = vec4(2, 2, 2, 1);
        return;
    }
    mat4 eyeView = gl_ViewIndex == 0 ? modelViewMatrix : rightView;
    mat4 eyeProjection = gl_ViewIndex == 0 ? projectionMatrix : rightProjection;
#else
    mat4 eyeView = modelViewMatrix;
    mat4 eyeProjection = projectionMatrix;
#endif
