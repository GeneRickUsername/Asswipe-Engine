#version 450

#define MAX_BONES 128

// Vertex Attributes
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;
layout(location = 3) in uvec4 inBoneIndices; // 4 bone indices per vertex
layout(location = 4) in vec4 inBoneWeights;  // 4 bone weights per vertex (sum to 1.0)

// Push Constants
layout(push_constant) uniform PushConstants {
    mat4 model;
    mat4 viewProj;
} pc;

// Bone Palette Uniform Buffer
layout(set = 1, binding = 0) uniform BoneBuffer {
    mat4 boneMatrices[MAX_BONES];
} u_Bones;

// Outputs to Fragment Shader
layout(location = 0) out vec3 outWorldPos;
layout(location = 1) out vec3 outNormal;
layout(location = 2) out vec2 outUV;

void main() {
    // 1. Calculate Skin Matrix by blending bone transforms
    mat4 skinMatrix = 
        u_Bones.boneMatrices[inBoneIndices.x] * inBoneWeights.x +
        u_Bones.boneMatrices[inBoneIndices.y] * inBoneWeights.y +
        u_Bones.boneMatrices[inBoneIndices.z] * inBoneWeights.z +
        u_Bones.boneMatrices[inBoneIndices.w] * inBoneWeights.w;

    // 2. Transform vertex position and normal in mesh space before model matrix
    vec4 localPosition = skinMatrix * vec4(inPosition, 1.0);
    vec3 localNormal   = mat3(skinMatrix) * inNormal;

    // 3. Transform to world space
    vec4 worldPosition = pc.model * localPosition;
    outWorldPos = worldPosition.xyz;

    mat3 normalMatrix = transpose(inverse(mat3(pc.model)));
    outNormal = normalize(normalMatrix * localNormal);

    outUV = inUV;
    gl_Position = pc.viewProj * worldPosition;
}