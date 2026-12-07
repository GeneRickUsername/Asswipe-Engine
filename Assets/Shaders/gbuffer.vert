#version 450

// Vertex Attributes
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

// Set 1, Binding 0: Dynamic SSBO for Instanced Draw Call
layout(std430, set = 1, binding = 0) readonly buffer InstanceBuffer {
    InstanceData instances[];
};

// Set 1, Binding 1: Global Bone Matrix SSBO
layout(std430, set = 1, binding = 1) readonly buffer GlobalBoneBuffer {
    mat4 globalBones[];
};

// Push Constants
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

    // boneBufferOffset is an absolute index into globalBones[]. 0 is a reserved identity slot, so 0 means unskinned
    // (static meshes, or a skinned mesh whose palette was not uploaded this frame and should draw in bind pose).
    float totalWeight = inBoneWeights.x + inBoneWeights.y + inBoneWeights.z + inBoneWeights.w;
    if (instance.boneBufferOffset > 0u && totalWeight > 0.001) {
        uint baseOffset = instance.boneBufferOffset;
        vec4 w = inBoneWeights / totalWeight; // renormalise in case the importer left a small drift

        mat4 skinMatrix =
            globalBones[baseOffset + inBoneIndices.x] * w.x +
            globalBones[baseOffset + inBoneIndices.y] * w.y +
            globalBones[baseOffset + inBoneIndices.z] * w.z +
            globalBones[baseOffset + inBoneIndices.w] * w.w;

        // Skin in mesh space first, then place the mesh in the world (C# row-vector matrices upload as GLSL column-major,
        // so worldMatrix * skinMatrix * v == v * skin * world on the CPU side).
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