#version 450

// Zero-texture procedural hair-card vertex shader (RDR2 Tier 3: human hairstyles, beards, manes, wolf ruffs, tails).
// Skins curved hair ribbons via globalBones[] and adds smooth non-clipping wind sway weighted by inColor.a (0 at root -> 1 at tip).

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;         // x = across card width (0..1), y = root->tip (0..1)
layout(location = 3) in vec4 inColor;      // rgb = per-card tint variation, a = tip wind mobility (0..1)
layout(location = 4) in uvec4 inBoneIndices;
layout(location = 5) in vec4 inBoneWeights;
layout(location = 6) in vec2 inUV1;        // x = per-card random seed (0..1), y = curl strength
layout(location = 7) in vec2 inUV2;        // x = card layer (0 inner / 1 outer), y = root AO (0.3..1.0)

struct InstanceData {
    mat4 worldMatrix;
    uint boneBufferOffset;
    uint materialSlotOffset;
    uint materialSlotCount;
    uint damageLayer;
    float glow;
    float clothWindX;
    float clothWindZ;
    float clothTime;
};

layout(std430, set = 1, binding = 0) readonly buffer InstanceBuffer {
    InstanceData instances[];
};

layout(std430, set = 1, binding = 1) readonly buffer GlobalBoneBuffer {
    mat4 globalBones[];
};

layout(push_constant) uniform HairPushConstants {
    mat4 viewProjection;
    vec4 hairRootColor; // rgb = root linear RGB, w = curl amplitude
    vec4 hairTipColor;  // rgb = tip linear RGB, w = time (s)
    vec4 hairWind;      // xyz = world wind vector, w = sheen strength
    vec4 hairAmbient;   // rgb = scene ambient fallback, w = pre-exposure scale
} pc;

layout(location = 0) out vec3 outWorldPos;
layout(location = 1) out vec3 outNormal;
layout(location = 2) out vec2 outUV;
layout(location = 3) out vec4 outColor;
layout(location = 4) out vec2 outCardMeta;   // x = cardSeed, y = rootAo
layout(location = 5) out vec3 outFlowDir;    // world-space approximate hair strand direction (downward/swept)
layout(location = 6) flat out float outGlow;

void main() {
    InstanceData instance = instances[gl_InstanceIndex];

    mat4 modelMatrix;
    float totalWeight = inBoneWeights.x + inBoneWeights.y + inBoneWeights.z + inBoneWeights.w;
    if (instance.boneBufferOffset > 0u && totalWeight > 0.001) {
        uint baseOffset = instance.boneBufferOffset;
        vec4 w = inBoneWeights / totalWeight;
        mat4 skinMatrix =
            globalBones[baseOffset + inBoneIndices.x] * w.x +
            globalBones[baseOffset + inBoneIndices.y] * w.y +
            globalBones[baseOffset + inBoneIndices.z] * w.z +
            globalBones[baseOffset + inBoneIndices.w] * w.w;
        modelMatrix = instance.worldMatrix * skinMatrix;
    } else {
        modelMatrix = instance.worldMatrix;
    }

    vec4 worldPosition = modelMatrix * vec4(inPosition, 1.0);
    mat3 normalMatrix = transpose(inverse(mat3(modelMatrix)));
    vec3 N = normalize(normalMatrix * inNormal);

    // Smooth non-clipping hair sway in the breeze (pinned at root where mobility=0, flowing at tips!)
    float mob = clamp(inColor.a, 0.0, 1.0);
    if (mob > 0.002) {
        float t = pc.hairTipColor.w;
        float phase = inUV1.x * 12.566 + inUV.y * 4.5 + t * 3.1;
        vec3 side = normalize(cross(N, vec3(0.0, 1.0, 0.001)));
        vec3 windDisp = pc.hairWind.xyz * (0.014 + 0.008 * sin(phase))
                      + side * (0.005 * sin(phase * 1.37));
        // Clamp inward normal motion so hair ribbons never blow inward through the face, skull, or neck!
        float inward = dot(windDisp, N);
        if (inward < 0.0) windDisp -= N * (inward * 0.92);
        worldPosition.xyz += windDisp * mob;
    }

    // Approximate root-to-tip tangent flow for Kajiya-Kay anisotropic sheen
    vec3 downDir = -normalize(mat3(instance.worldMatrix)[1]);
    vec3 flow = downDir - N * dot(downDir, N);
    if (length(flow) < 0.05) flow = -normalize(mat3(instance.worldMatrix)[2]);

    outWorldPos = worldPosition.xyz;
    outNormal = N;
    outUV = inUV;
    outColor = inColor;
    outCardMeta = vec2(inUV1.x, inUV2.y);
    outFlowDir = normalize(flow);
    outGlow = instance.glow;

    gl_Position = pc.viewProjection * worldPosition;
}
