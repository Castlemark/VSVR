#version 400 core
uniform sampler2D sceneTex;
uniform sampler2D glowTex;
uniform sampler2D historyScene;
uniform sampler2D historyGlow;
uniform sampler2D depthTex;
uniform sampler2D motionTex;
uniform sampler2D historyDepth;
uniform vec2 renderSize;
uniform vec2 jitterPx;
uniform vec2 prevJitterPx;
uniform mat4 invViewProjJittered;
uniform mat4 prevViewProj;
uniform mat4 viewMatrix;
uniform vec3 cameraDelta;
uniform int resetHistory;
in vec2 texCoord;
#include vulkanstory-taa-stereo.ash
void main() {
    resolveEye(sceneTex, glowTex, historyScene, historyGlow, depthTex, motionTex, historyDepth);
}
