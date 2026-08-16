#version 450

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;
layout(location = 3) in uvec4 inBoneIndices;
layout(location = 4) in vec4 inBoneWeights;

// Uniform Buffer or SSBO containing up to 64 bone matrices
layout(binding = 0) uniform BoneMatrices {
    mat4 bones[64];
} u_Bones;

layout(push_constant) uniform PushConstants {
    mat4 mvp;
} u_Push;

void main() {
    // Accumulate skin matrix weighting
    mat4 skinMatrix = 
        inBoneWeights.x * u_Bones.bones[inBoneIndices.x] +
        inBoneWeights.y * u_Bones.bones[inBoneIndices.y] +
        inBoneWeights.z * u_Bones.bones[inBoneIndices.z] +
        inBoneWeights.w * u_Bones.bones[inBoneIndices.w];

    vec4 skinnedPosition = skinMatrix * vec4(inPosition, 1.0);
    
    gl_Position = u_Push.mvp * skinnedPosition;
}