#version 450

// Vertex Attributes (Matching C# Vertex Struct)
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;
layout(location = 3) in vec4 inColor;
layout(location = 4) in uvec4 inBoneIndices;
layout(location = 5) in vec4 inBoneWeights;

struct InstanceData {
    mat4 worldMatrix;
    uint boneBufferOffset;
    uint padding0;
    uint padding1;
    uint padding2;
};

// Set 0, Binding 0: Dynamic SSBO for Instanced Draw Call
layout(std430, set = 1, binding = 0) readonly buffer InstanceBuffer {
    InstanceData instances[];
};

// Set 1, Binding 0: Global Bone Matrix SSBO
layout(std430, set = 1, binding = 1) readonly buffer GlobalBoneBuffer {
    mat4 globalBones[];
};

// Push Constants (64 Bytes total)
layout(push_constant) uniform PushConstants {
    mat4 viewProjection;
} pc;

// Stage Outputs to Fragment Shader
layout(location = 0) out vec3 outWorldPos;
layout(location = 1) out vec3 outNormal;
layout(location = 2) out vec2 outUV;
layout(location = 3) out vec4 outColor;

void main() {
    InstanceData instance = instances[gl_InstanceIndex];

    mat4 modelMatrix;

    // Check if instance uses skinning (non-zero bone offset)
    if (instance.boneBufferOffset > 0) {
        uint baseOffset = instance.boneBufferOffset;

        // Compute skeletal transform matrix for this specific instance
        mat4 skinMatrix = 
            globalBones[baseOffset + inBoneIndices.x] * inBoneWeights.x +
            globalBones[baseOffset + inBoneIndices.y] * inBoneWeights.y +
            globalBones[baseOffset + inBoneIndices.z] * inBoneWeights.z +
            globalBones[baseOffset + inBoneIndices.w] * inBoneWeights.w;

        float totalWeight = inBoneWeights.x + inBoneWeights.y + inBoneWeights.z + inBoneWeights.w;
        if (totalWeight < 0.001) {
            skinMatrix = mat4(1.0);
        }

        modelMatrix = instance.worldMatrix * skinMatrix;
    } else {
        modelMatrix = instance.worldMatrix;
    }

    vec4 worldPosition = modelMatrix * vec4(inPosition, 1.0);
    outWorldPos = worldPosition.xyz;

    mat3 normalMatrix = transpose(inverse(mat3(modelMatrix)));
    outNormal = normalize(normalMatrix * inNormal);

    outUV = inUV;
    outColor = inColor;

    gl_Position = pc.viewProjection * worldPosition;
}