#version 450

// Procedural shell-textured fur vertex shader (100% compatible with GBuffer vertex & descriptor layout).
// Extrudes skinned vertices outward along their world normal with quadratic gravity + wind droop,
// and forwards 3D bind-pose position for seamless, stretch-free procedural cellular/clump hashing!

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;
layout(location = 3) in vec4 inColor;       // rgb = base/paint color; a = per-vertex fur length scale (0..1)
layout(location = 4) in uvec4 inBoneIndices;
layout(location = 5) in vec4 inBoneWeights;
layout(location = 6) in vec2 inUV1;
layout(location = 7) in vec2 inUV2;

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

layout(push_constant) uniform FurPushConstants {
    mat4 viewProjection;
    vec4 furGeom;    // x = length (m), y = density (strands/m), z = clumpiness (0..1), w = droop (0..1)
    vec4 furShell;   // x = shellIndex (0..N-1), y = shellCount (N), z = thickness (0.25..1.0), w = time (s)
    vec4 furColor;   // rgb = tip color, w = tipMix (0..1)
    vec4 furWind;    // xyz = world wind vector, w = root AO floor (0.15..0.5)
} pc;

layout(location = 0) out vec3 outWorldPos;
layout(location = 1) out vec3 outNormal;
layout(location = 2) out vec2 outUV;
layout(location = 3) out vec4 outColor;
layout(location = 4) out vec2 outUV2;
layout(location = 5) flat out vec2 outTriangleData;
layout(location = 6) flat out uint outMaterialSlot;
layout(location = 7) flat out uint outDamageLayer;
layout(location = 8) flat out float outGlow;
layout(location = 9) out vec3 outBindPos;
layout(location = 10) out vec3 outBindNormal;
layout(location = 11) out vec3 outCombDir;
layout(location = 12) out float outShellH;

uint MaterialSlotOf(float along, uint offset, uint count) {
    if (count == 0u) return 0u;
    along = clamp(along, 0.0, 1.0);
    return offset + min(uint(along * float(count)), count - 1u) + 1u;
}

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

    float shellH = (pc.furShell.x + 1.0) / max(pc.furShell.y, 1.0);
    float localScale = clamp(inColor.a, 0.0, 1.0);
    float localLen = pc.furGeom.x * localScale;
    float droop = clamp(pc.furGeom.w, 0.0, 1.2);

    // Anatomical animal coat flow (RDR2-style tangential combing):
    // Top of back/neck/head sweeps smoothly head-to-tail (-Z), while flanks and limbs comb downward (-Y) & slightly back!
    vec3 bodyUp = normalize(mat3(instance.worldMatrix)[1]);
    vec3 bodyBack = -normalize(mat3(instance.worldMatrix)[2]);
    float topWeight = smoothstep(-0.15, 0.72, dot(N, bodyUp));
    vec3 rawComb = normalize(mix(-bodyUp * 0.90 + bodyBack * 0.36, bodyBack * 0.94 - bodyUp * 0.28, topWeight));
    vec3 combTan = rawComb - N * dot(rawComb, N);
    float combLen = length(combTan);
    combTan = combLen > 1e-4 ? (combTan / combLen) : normalize(bodyBack - N * dot(bodyBack, N) + vec3(1e-4));

    // Gentle living breeze ripple along the coat
    float t = pc.furShell.w;
    float swayPhase = dot(inPosition, vec3(9.0, 6.0, 11.0)) + t * 3.6;
    vec3 breeze = pc.furWind.xyz * (0.006 + 0.003 * sin(swayPhase));
    vec3 breezeTan = breeze - N * min(dot(breeze, N), 0.0) * 0.85;

    // Combed extrusion: sleek coats (high droop) lay back at ~30-40 deg off the skin so hair shingles smoothly;
    // woolly coats (low droop) keep higher outward loft!
    float loftFactor = mix(0.88, 0.56, clamp(droop, 0.0, 1.0));
    float combFactor = 1.22 * droop;
    float curveH = pow(shellH, 1.32);

    worldPosition.xyz += N * (shellH * localLen * loftFactor)
                       + combTan * (curveH * localLen * combFactor)
                       + breezeTan * (shellH * shellH);

    outWorldPos = worldPosition.xyz;
    outNormal = N;
    outUV = inUV;
    outColor = inColor;
    outUV2 = inUV2;
    outTriangleData = inUV1;
    outMaterialSlot = MaterialSlotOf(inUV1.x, instance.materialSlotOffset, instance.materialSlotCount);
    outDamageLayer = instance.damageLayer;
    outGlow = instance.glow;
    outBindPos = inPosition;
    outBindNormal = normalize(inNormal);
    outCombDir = combTan;
    outShellH = shellH;

    gl_Position = pc.viewProjection * worldPosition;
}
