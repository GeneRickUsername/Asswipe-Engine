#version 450

// Vertex Attributes
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;
layout(location = 3) in uvec4 inBoneIndices; // Up to 4 bone influences per vertex
layout(location = 4) in vec4 inBoneWeights;  // Must sum to 1.0

layout(push_constant) uniform PushConstants {
    mat4 model;
    mat4 viewProj;
} pc;

// Bone Palette Storage Buffer (SSBO) or UBO
// Using an SSBO allows binding large bone arrays without hitches
layout(std140, binding = 0, set = 1) readonly buffer BoneMatrices {
    mat4 bones[];
} boneSSBO;

layout(location = 0) out vec3 outWorldPos;
layout(location = 1) out vec3 outNormal;
layout(location = 2) out vec2 outUV;

void main() {
    // 1. Calculate Skinning Matrix (Weighted Linear Combination)
    mat4 skinMatrix = 
        boneSSBO.bones[inBoneIndices.x] * inBoneWeights.x +
        boneSSBO.bones[inBoneIndices.y] * inBoneWeights.y +
        boneSSBO.bones[inBoneIndices.z] * inBoneWeights.z +
        boneSSBO.bones[inBoneIndices.w] * inBoneWeights.w;

    // 2. Transform Position and Normal into Model Space via Skin Matrix
    vec4 localPosition = skinMatrix * vec4(inPosition, 1.0);
    vec3 localNormal   = mat3(skinMatrix) * inNormal;

    // 3. Transform to World Space via Root Model Matrix
    vec4 worldPosition = pc.model * localPosition;
    outWorldPos = worldPosition.xyz;

    mat3 normalMatrix = transpose(inverse(mat3(pc.model)));
    outNormal = normalize(normalMatrix * localNormal);

    outUV = inUV;

    gl_Position = pc.viewProj * worldPosition;
}