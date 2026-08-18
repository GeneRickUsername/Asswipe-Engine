#version 450

// Render Target Outputs
layout(location = 0) out vec4 outPosition;
layout(location = 1) out vec4 outNormal;
layout(location = 2) out vec4 outAlbedo;
layout(location = 3) out vec4 outPBRParams; // Roughness, Metallic, AO

// Inputs from Vertex Shader
layout(location = 0) in vec3 inWorldPos;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;

layout(set = 1, binding = 0) uniform sampler2D samplerAlbedo;
layout(set = 1, binding = 1) uniform sampler2D samplerNormalMap;
layout(set = 1, binding = 2) uniform sampler2D samplerRoughnessMetal;

void main() {
    outPosition  = vec4(inWorldPos, 1.0);
    outNormal    = vec4(normalize(inNormal), 1.0);
    outAlbedo    = texture(samplerAlbedo, inUV);
    
    vec2 roughMetal = texture(samplerRoughnessMetal, inUV).gb;
    outPBRParams = vec4(roughMetal.x, roughMetal.y, 1.0, 1.0); // Roughness, Metallic, AO
}