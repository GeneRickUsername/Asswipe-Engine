#version 450

// Vertex Attributes
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;

// Uniforms (Push Constants or Uniform Buffer)
layout(push_constant) uniform PushConstants {
    mat4 model;
    mat4 viewProj;
} pc;

// Outputs to Fragment Shader (GBuffer)
layout(location = 0) out vec3 outWorldPos;
layout(location = 1) out vec3 outNormal;
layout(location = 2) out vec2 outUV;

void main() {
    vec4 worldPosition = pc.model * vec4(inPosition, 1.0);
    
    outWorldPos = worldPosition.xyz;
    
    // Normal matrix to handle non-uniform scaling
    mat3 normalMatrix = transpose(inverse(mat3(pc.model)));
    outNormal = normalize(normalMatrix * inNormal);
    
    outUV = inUV;
    
    gl_Position = pc.viewProj * worldPosition;
}