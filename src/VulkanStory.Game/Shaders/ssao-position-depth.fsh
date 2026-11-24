#version 330 core

uniform sampler2D gPosition;

out float outDepth;

void main(void)
{
	outDepth = texelFetch(gPosition, ivec2(gl_FragCoord.xy), 0).z;
}
