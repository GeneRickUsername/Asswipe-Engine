#version 450

// Vertex Attributes matching C# Vertex struct
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;
layout(location = 3) in vec4 inColor;       // Location 3: Color (R32G32B32A32_SFLOAT)
layout(location = 4) in uvec4 inBoneIndices; // Location 4: BoneIndices (R32G32B32A32_UINT)
layout(location = 5) in vec4 inBoneWeights; // Location 5: BoneWeights (R32G32B32A32_SFLOAT)

// Push Constants
layout(push_constant) uniform PushConstants {
    mat4 model;
    mat4 viewProj;
} pc;

// Set 1: Bone SSBO
layout(set = 1, binding = 0) readonly buffer BoneBuffer {
    mat4 boneMatrices[];
} bones;

// Outputs to Fragment Pass
layout(location = 0) out vec3 outWorldPos;
layout(location = 1) out vec3 outNormal;
layout(location = 2) out vec2 outUV;
layout(location = 3) out vec4 outColor;

void main() {
    // 1. Calculate skinning matrix
    mat4 skinMatrix = 
        inBoneWeights.x * bones.boneMatrices[inBoneIndices.x] +
        inBoneWeights.y * bones.boneMatrices[inBoneIndices.y] +
        inBoneWeights.z * bones.boneMatrices[inBoneIndices.z] +
        inBoneWeights.w * bones.boneMatrices[inBoneIndices.w];

    float totalWeight = inBoneWeights.x + inBoneWeights.y + inBoneWeights.z + inBoneWeights.w;
    if (totalWeight < 0.001) {
        skinMatrix = mat4(1.0);
    }

    // 2. Apply skinning + model transformation
    mat4 skinModel = pc.model * skinMatrix;
    vec4 worldPosition = skinModel * vec4(inPosition, 1.0);

    outWorldPos = worldPosition.xyz;

    mat3 normalMatrix = transpose(inverse(mat3(skinModel)));
    outNormal = normalize(normalMatrix * inNormal);

    outUV = inUV;
    outColor = inColor;

    gl_Position = pc.viewProj * worldPosition;
}