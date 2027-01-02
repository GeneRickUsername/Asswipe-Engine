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
    vec4 actorPush;     // xyz = player/actor pos relative to camera (m), w = push radius (m; 0 = disabled)
} pc;

layout(location = 0) out vec3 v_RelPos;
layout(location = 1) out vec3 v_Normal;
layout(location = 2) out vec2 v_UV;
layout(location = 3) out vec4 v_TintAO;   // rgb = combined tint * canopyAO, a = fade [0..1]
layout(location = 4) flat out vec2 v_FadeDist; // x = fadePolarity (0=fadeOut, 1=fadeIn), y = distance (m)

vec3 qrot(vec4 q, vec3 v) {
    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
}

// Rigid length-preserving small-angle bend around a pivot (no stretchy sine-wave shear!).
vec3 bendRigid(vec3 p, vec3 pivot, vec2 tiltXZ) {
    vec3 rel = p - pivot;
    float len = length(rel);
    if (len < 1e-4) return p;
    vec3 bent = rel + vec3(tiltXZ.x * rel.y, -(tiltXZ.x * rel.x + tiltXZ.y * rel.z) * 0.35, tiltXZ.y * rel.y);
    return pivot + normalize(bent) * len;
}

void main() {
    GpuFoliageInstance inst = instances[gl_InstanceIndex];
    float scale = inst.posScale.w;
    vec3 localPos = inPosition * scale;
    vec3 localN = inNormal;

    // Alan Wake 2–style hierarchical GPU bone-wind + traveling forest gust waves + systemic shelter damping + actor push-through!
    // inst.fadeParams.w = shelter factor [0..1] where 0 = fully exposed (default), 1 = sheltered indoors/leeward.
    float exposure = clamp(1.0 - inst.fadeParams.w, 0.08, 1.0);
    float windStr = pc.windTime.y * exposure;
    if (windStr > 0.0001) {
        float t = pc.windTime.x;
        float phase = inst.tintPhase.w;
        float swayW = clamp(inColor.r, 0.0, 1.0);
        float flutterW = clamp(inColor.g, 0.0, 1.0);
        float branchPhase = inColor.a * 6.2831853;
        float branchFlex = clamp(inBoneWeights.w, 0.0, 1.0);

        // Coherent traveling forest wind gust wave across space (ripples across canopies instead of uniform wobbling)
        float spatialWave = dot(inst.posScale.xz, vec2(0.085, 0.055));
        float macroGust = 0.55 + 0.45 * sin(t * 0.65 - spatialWave);
        float gustX = (sin(t * 1.15 + phase) * 0.65 + sin(t * 2.35 + phase * 1.7 + localPos.y * 0.25) * 0.35) * macroGust;
        float gustZ = (cos(t * 0.92 + phase * 1.3) * 0.48 + sin(t * 1.85 + phase * 2.1 - spatialWave) * 0.22) * macroGust;

        // Level 1 (Branch / Frond / Hanging-Vine Bone): independent rigid rotation around local branch socket!
        if (branchFlex > 0.001) {
            vec3 pivot = inBoneWeights.xyz * scale;
            float bp = t * 2.65 + phase + branchPhase;
            vec2 limbTilt = vec2(sin(bp) * 0.85 + gustX * 0.5, cos(bp * 1.17 + 1.3) * 0.70 + gustZ * 0.5) * (windStr * branchFlex * 0.42);
            localPos = bendRigid(localPos, pivot, limbTilt);
        }

        // Level 2 (Trunk Bone): rigid length-preserving crown lean around the root (0,0,0)
        float rootLean = windStr * swayW * 0.24;
        localPos = bendRigid(localPos, vec3(0.0), vec2(gustX, gustZ) * rootLean);

        // Level 3 (High-frequency twig & leaf-card flutter)
        float fl = pc.windTime.z * exposure * flutterW * scale;
        if (fl > 0.0001) {
            float fp = t * 5.2 + phase * 3.1 + branchPhase + dot(inPosition, vec3(2.3, 1.7, 2.9));
            localPos += localN * (sin(fp) * fl) + vec3(cos(fp * 1.3), sin(fp * 0.9) * 0.5, sin(fp * 1.1)) * (fl * 0.6);
        }
    }

    vec3 relPos = inst.posScale.xyz + qrot(inst.rotation, localPos);

    // Local character / vehicle push-through deflection (ferns, bushes, hanging vines, and low branches part smoothly around actor!)
    if (pc.actorPush.w > 0.05) {
        vec3 fromActor = relPos - pc.actorPush.xyz;
        float horizDist = length(fromActor.xz);
        float pushR = pc.actorPush.w;
        if (horizDist < pushR && abs(fromActor.y) < 1.8) {
            float flexW = max(clamp(inColor.g, 0.0, 1.0), clamp(inBoneWeights.w, 0.0, 1.0));
            float falloff = (1.0 - horizDist / pushR);
            falloff = falloff * falloff * (1.0 - clamp(abs(fromActor.y) / 1.8, 0.0, 1.0)) * flexW;
            vec2 pushDir = horizDist > 1e-3 ? (fromActor.xz / horizDist) : vec2(1.0, 0.0);
            relPos.xz += pushDir * (falloff * 0.65);
            relPos.y -= falloff * 0.22;
        }
    }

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
