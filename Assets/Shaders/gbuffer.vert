#version 450

// Vertex Attributes
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;      // UV0: full mesh UVs (effects: dirt / damage masks)
layout(location = 3) in vec4 inColor;
layout(location = 4) in uvec4 inBoneIndices;
layout(location = 5) in vec4 inBoneWeights;
layout(location = 6) in vec2 inUV1;     // x = material slot, y = extra per-triangle data
layout(location = 7) in vec2 inUV2;     // detail / overlay UVs

struct InstanceData {
    mat4 worldMatrix; // from the origin of the scene, near the camera
    uint boneBufferOffset;
    uint materialSlotOffset; // absolute index into the material slot SSBO (set 2, binding 0)
    uint materialSlotCount;  // 0 = no surface materials: draw the old way
    uint damageLayer;        // layer of this body's damage texture (set 2, binding 3); 0 = none
    float glow; float a, b, c;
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
layout(location = 4) out vec2 outUV2;
// Flat: a triangle takes these from its provoking (first) vertex, which makes UV1 per-triangle data.
layout(location = 5) flat out vec2 outTriangleData;
layout(location = 6) flat out uint outMaterialSlot; // 1 + absolute index of the triangle's material slot, 0 = none: draw the old way
layout(location = 7) flat out uint outDamageLayer;
layout(location = 8) flat out float outGlow;

// Which slot of the material a triangle has. UV1.x is a whole number kept as a float: divided by how many slots there are it says how far
// along them it lies (0..1), and that picks the slot. Past the last one is the last one.
uint MaterialSlotOf(float number, uint offset, uint count) {
    if (count == 0u) return 0u;
    float along = clamp((number + 0.5) / float(count), 0.0, 1.0);
    return offset + min(uint(along * float(count)), count - 1u) + 1u;
}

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
    outUV2 = inUV2;
    outGlow = instance.glow;
    outTriangleData = inUV1;
    outMaterialSlot = MaterialSlotOf(inUV1.x, instance.materialSlotOffset, instance.materialSlotCount);
    outDamageLayer = instance.damageLayer;

    gl_Position = pc.viewProjection * worldPosition;
}