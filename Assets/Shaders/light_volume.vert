#version 450

// Vertex input matching your standard Vertex layout
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inTexCoord;

// Light Volume Uniform Block (bound to Set 0)
layout(set = 0, binding = 4) uniform LightVolumeBuffer {
    mat4 modelViewProjection; // Transform bounding sphere/cone to clip space
    vec4 lightPosition;
    vec4 lightColor;
    float lightRadius;
} lightData;

void main() {
    // Transform light volume geometry (e.g., icosphere/cone) to clip space
    gl_Position = lightData.modelViewProjection * vec4(inPosition, 1.0);
}