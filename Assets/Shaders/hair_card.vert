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
    uint clothSimOffset;
    uint pad0;
    uint pad1;
    uint pad2;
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

    // Check if 10-point hair physics + hat adaptation matrices were packed into globalBones[simBase..simBase+2]
    bool hasSim = instance.materialSlotCount > 0u && instance.materialSlotOffset > 0u;
    vec3 localPos = inPosition;
    float mob = clamp(inColor.a, 0.0, 1.0);
    vec3 physWorldDisp = vec3(0.0);

    if (hasSim) {
        uint simBase = instance.materialSlotOffset;
        mat4 m0 = globalBones[simBase];
        mat4 m1 = globalBones[simBase + 1u];
        mat4 m2 = globalBones[simBase + 2u];

        float hatCompress = clamp(m2[0].w, 0.0, 1.0);
        float fullTuck    = clamp(m2[1].w, 0.0, 1.0);
        vec3 headCenter   = m2[2].xyz;
        float headRadY    = max(m2[2].w, 0.06);
        vec3 hatRim       = m2[3].xyz; // x = rimFront, y = rimSide, z = rimBack (relative to cranium center Y)

        vec3 rel = localPos - headCenter;
        float yaw = atan(rel.x, rel.z); // 0 = front (+Z), +/-PI = back (-Z)
        float absYaw = abs(yaw);

        // 1. AUTOMATIC HAT / HELMET ADAPTATION (bind-pose space -> locked to the head bone with zero drift!)
        if (hatCompress > 0.001) {
            float halfPi = 1.5707963;
            float rimY;
            if (absYaw < halfPi) {
                rimY = mix(hatRim.x, hatRim.y, smoothstep(0.0, halfPi, absYaw));
            } else {
                rimY = mix(hatRim.y, hatRim.z, smoothstep(halfPi, 3.1415926, absYaw));
            }
            // Compress/tuck hair above the hat brim smoothly onto the skull so ZERO strands poke through hats or helmets,
            // while lower hanging hair below the brim stays lush and swings freely beneath the rim!
            float aboveRim = smoothstep(rimY - 0.032, rimY + 0.012, rel.y);
            float tuckMask = max(aboveRim, fullTuck * smoothstep(rimY - 0.14, rimY - 0.02, rel.y)) * hatCompress;
            if (tuckMask > 0.001) {
                // Pull outer hair layers cleanly inward toward the cranium surface (scalp cap stays flush, outer ribbons tuck in)
                float radialDist = length(rel);
                float tuckDepth = (inUV1.x < 0.0 ? 0.010 : 0.026) + max(0.0, radialDist - headRadY) * 0.42;
                vec3 radialOut = normalize(rel + vec3(0.0, 1e-4, 0.0));
                localPos -= radialOut * (tuckDepth * tuckMask);
                // Damp motion under the hat crown so wind/sprinting never pushes tucked hair out through the hat!
                mob *= (1.0 - tuckMask * 0.94);
            }
        }

        // 2. 10-POINT GUIDE INTERPOLATION (8 perimeter azimuth guides + 2 upper crown guides!)
        float aNorm = fract(yaw / 6.2831853) * 8.0; // 0..8
        int i0 = int(floor(aNorm)) & 7;
        int i1 = (i0 + 1) & 7;
        float f = smoothstep(0.0, 1.0, fract(aNorm));

        vec3 guides[8];
        guides[0] = m0[0].xyz; guides[1] = m0[1].xyz; guides[2] = m0[2].xyz; guides[3] = m0[3].xyz;
        guides[4] = m1[0].xyz; guides[5] = m1[1].xyz; guides[6] = m1[2].xyz; guides[7] = m1[3].xyz;

        vec3 perimDisp = mix(guides[i0], guides[i1], f);
        vec3 crownDisp = mix(m2[1].xyz, m2[0].xyz, smoothstep(-0.04, 0.04, rel.x));
        float crownWeight = smoothstep(0.02, headRadY * 0.95, rel.y) * 0.55;
        physWorldDisp = mix(perimDisp, crownDisp, crownWeight);
    }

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

    vec4 worldPosition = modelMatrix * vec4(localPos, 1.0);
    mat3 normalMatrix = transpose(inverse(mat3(modelMatrix)));
    vec3 N = normalize(normalMatrix * inNormal);

    // Combine 10-point spring-mass guide motion + fine per-strand breeze shimmer (strictly clamped outside skull/neck!)
    if (mob > 0.002) {
        float t = pc.hairTipColor.w;
        float phase = inUV1.x * 12.566 + inUV.y * 4.5 + t * 3.1;
        vec3 side = normalize(cross(N, vec3(0.0, 1.0, 0.001)));
        vec3 fineFlutter = hasSim
            ? (side * (0.004 * sin(phase * 1.37)) + pc.hairWind.xyz * (0.004 * sin(phase)))
            : (pc.hairWind.xyz * (0.014 + 0.008 * sin(phase)) + side * (0.005 * sin(phase * 1.37)));
        vec3 totalDisp = physWorldDisp + fineFlutter;
        // Clamp inward normal motion so hair ribbons never blow or swing inward through the face, skull, or neck!
        float inward = dot(totalDisp, N);
        if (inward < 0.0) totalDisp -= N * (inward * 0.92);
        worldPosition.xyz += totalDisp * mob;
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
