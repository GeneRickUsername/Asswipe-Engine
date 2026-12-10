// depth_debug.frag
#version 450

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 outColor;

layout(binding = 0) uniform sampler2D depthMap;

const float NEAR = 0.1; 
const float FAR  = 100.0;

float LinearizeDepth(float depth) 
{
    // Reversed Z (1 = near, 0 = far): flip back to the usual 0..1 depth, then linearise.
    depth = 1.0 - depth;
    return (NEAR * FAR) / (FAR - depth * (FAR - NEAR)); 
}

void main() 
{
    float z = texture(depthMap, inUV).r;
    
    // Normalize to [0,1] for visualization
    float linearZ = LinearizeDepth(z) / FAR; 
    
    outColor = vec4(vec3(linearZ), 1.0);
}