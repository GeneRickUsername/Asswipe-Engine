#version 450

// Auto-baked 8x8 hemi-octahedral impostor billboard vertex shader (6 verts per instance, no vertex buffer).
struct GpuFoliageInstance {
    vec4 posScale;      // xyz = bounding-sphere center relative to camera (m), w = billboard half-size (boundsRadius * scale)
    vec4 rotation;      // xyzw = tree orientation quaternion in camera-aligned world space
    vec4 tintPhase;     // rgb = biome/instance tint, a = wind phase
    vec4 fadeParams;    // x = fade [0..1], y = fadePolarity (0/1), z = dist (m), w = unused
};

layout(std430, set = 0, binding = 0) readonly buffer ImpostorInstances {
    GpuFoliageInstance instances[];
};

layout(push_constant) uniform ImpostorPush {
    mat4 viewProj;
    vec4 gridParams;    // x = gridSize (8), y = materialId / 255.0, z = roughness, w = alphaCutoff
    vec4 windTime;      // x = time (s), y = windStrength, z = sss, w = specular
    vec4 tintExtra;     // rgb = species tint, w = unused
} pc;

layout(location = 0) out vec2 v_QuadUV;         // [0..1] across billboard
layout(location = 1) flat out vec3 v_LocalView; // unit camera direction in tree's local frame (Y >= 0)
layout(location = 2) flat out vec4 v_Rot;       // tree world quaternion (to rotate baked object normals into world space)
layout(location = 3) flat out vec4 v_TintFade;  // rgb = tint, a = fade [0..1]
layout(location = 4) flat out vec2 v_FadeDist;  // x = fadePolarity, y = dist (m)

vec3 qrot(vec4 q, vec3 v) {
    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
}

vec3 qrotInv(vec4 q, vec3 v) {
    return qrot(vec4(-q.xyz, q.w), v);
}

void main() {
    GpuFoliageInstance inst = instances[gl_InstanceIndex];
    const vec2 corners[6] = vec2[6](
        vec2(-1.0, -1.0), vec2( 1.0, -1.0), vec2( 1.0,  1.0),
        vec2(-1.0, -1.0), vec2( 1.0,  1.0), vec2(-1.0,  1.0)
    );
    vec2 c = corners[gl_VertexIndex % 6];

    vec3 centerRel = inst.posScale.xyz;
    float radius = inst.posScale.w;

    // View direction from tree center toward camera in world space & in tree-local space
    vec3 toCamWorld = normalize(-centerRel);
    vec3 localView = normalize(qrotInv(inst.rotation, toCamWorld));
    localView.y = max(localView.y, 0.001);
    localView = normalize(localView);

    // Match ImpostorBaker's exact camera-plane tangent basis in tree-local space, then rotate to world space
    vec3 upRef = abs(localView.y) > 0.985 ? vec3(0.0, 0.0, -1.0) : vec3(0.0, 1.0, 0.0);
    vec3 rightLocal = normalize(cross(upRef, localView));
    vec3 upLocal = cross(localView, rightLocal);

    vec3 rightWorld = qrot(inst.rotation, rightLocal);
    vec3 upWorld = qrot(inst.rotation, upLocal);

    // Gentle far-distance crown sway so impostors stay alive in the wind
    float swayAmt = pc.windTime.y * 0.45 * max(0.0, c.y + 0.35);
    vec3 windOff = rightWorld * (sin(pc.windTime.x * 1.15 + inst.tintPhase.w) * swayAmt);

    // Slight forward bias toward camera so billboards never clip into steep hillsides at their base
    vec3 relPos = centerRel + rightWorld * (c.x * radius) + upWorld * (c.y * radius) + windOff;
    gl_Position = pc.viewProj * vec4(relPos, 1.0);

    v_QuadUV = vec2(c.x * 0.5 + 0.5, 0.5 - c.y * 0.5);
    v_LocalView = localView;
    v_Rot = inst.rotation;
    v_TintFade = vec4(inst.tintPhase.rgb * pc.tintExtra.rgb, inst.fadeParams.x);
    v_FadeDist = vec2(inst.fadeParams.y, inst.fadeParams.z);
}
