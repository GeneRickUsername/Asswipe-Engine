#version 450

// Matches Asswipe.Client.Graphics.Buffers.Vertex layout
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;
layout(location = 3) in vec4 inColor;   // R = trunk/branch sway, G = leaf flutter, B = canopy AO
layout(location = 4) in uvec4 inBoneIds;
layout(location = 5) in vec4 inBoneWeights;
layout(location = 6) in vec2 inUV1;
layout(location = 7) in vec2 inUV2;

struct GpuFoliageInstance {
    vec4 posScale;      // xyz = position relative to camera (m), w = uniform scale
    vec4 rotation;      // xyzw = unit quaternion in camera-aligned world space
    vec4 tintPhase;     // rgb = biome/instance tint, a = wind phase (rad)
    vec4 fadeParams;    // x = fade [0..1] (1=opaque, <1=Bayer dither out), y = isFadingIn (0/1), z = dist (m), w = unused
};

layout(std430, set = 0, binding = 0) readonly buffer FoliageInstances {
    GpuFoliageInstance instances[];
};

layout(push_constant) uniform FoliagePush {
    mat4 viewProj;      // 64 bytes
    vec4 windTime;      // x = time (s), y = windStrength, z = windFlutter, w = alphaCutoff
    vec4 matParams;     // x = roughness, y = materialId / 255.0, z = flags (bit0=isLeaf, bit1=hasNormal, bit2=hasHeight, bit3=spom), w = pomDepth
    vec4 tintCurv;      // rgb = submesh tint, w = silhouetteCurvature
} pc;

layout(location = 0) out vec3 v_RelPos;
layout(location = 1) out vec3 v_Normal;
layout(location = 2) out vec2 v_UV;
layout(location = 3) out vec4 v_TintAO;   // rgb = combined tint * canopyAO, a = fade [0..1]
layout(location = 4) flat out vec2 v_FadeDist; // x = fadePolarity (0=fadeOut, 1=fadeIn), y = distance (m)

vec3 qrot(vec4 q, vec3 v) {
    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
}

void main() {
    GpuFoliageInstance inst = instances[gl_InstanceIndex];
    vec3 localPos = inPosition * inst.posScale.w;

    // Two-frequency organic wind animation driven by vertex color (R = trunk sway, G = leaf flutter)
    float windStr = pc.windTime.y;
    if (windStr > 0.0001) {
        float t = pc.windTime.x;
        float phase = inst.tintPhase.w;
        float swayW = clamp(inColor.r, 0.0, 1.0);
        float flutterW = clamp(inColor.g, 0.0, 1.0);

        // Low-frequency trunk & crown lean
        float gust = sin(t * 1.15 + phase) * 0.65 + sin(t * 2.35 + phase * 1.7 + localPos.y * 0.25) * 0.35;
        vec3 sway = vec3(gust, 0.0, cos(t * 0.92 + phase * 1.3) * 0.45) * (windStr * swayW * inst.posScale.w);

        // High-frequency twig/leaf card flutter
        float fl = pc.windTime.z * flutterW * inst.posScale.w;
        if (fl > 0.0001) {
            float fp = t * 5.2 + phase * 3.1 + dot(inPosition, vec3(2.3, 1.7, 2.9));
            sway += inNormal * (sin(fp) * fl) + vec3(cos(fp * 1.3), sin(fp * 0.9) * 0.5, sin(fp * 1.1)) * (fl * 0.6);
        }
        localPos += sway;
    }

    vec3 relPos = inst.posScale.xyz + qrot(inst.rotation, localPos);
    vec3 localN = inNormal;
    if ((uint(pc.matParams.z + 0.5) & 1u) != 0u) {
        // Volumetric spherical-canopy normal in tree-local space: eliminates harsh flat-card faceting across curved
        // planets so LOD0 canopies shade smoothly from sunlit crown to shaded core and match impostors seamlessly!
        vec3 canopyDir = normalize(vec3(inPosition.x, max(inPosition.y * 0.45, 0.25), inPosition.z) + vec3(0.0, 0.45, 0.0));
        localN = normalize(mix(localN, canopyDir, 0.78));
    }
    vec3 worldN = normalize(qrot(inst.rotation, localN));

    gl_Position = pc.viewProj * vec4(relPos, 1.0);
    v_RelPos = relPos;
    v_Normal = worldN;
    v_UV = inUV;

    float canopyAO = clamp(inColor.b, 0.48, 1.08);
    v_TintAO = vec4(inst.tintPhase.rgb * pc.tintCurv.rgb * canopyAO, inst.fadeParams.x);
    v_FadeDist = vec2(inst.fadeParams.y, inst.fadeParams.z);
}
