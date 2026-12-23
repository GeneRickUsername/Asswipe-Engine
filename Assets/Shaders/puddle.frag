#version 450

struct Puddle {
    vec4 centerRadius;
    vec4 color;
    vec4 params;
    vec4 normal;       // xyz away from the surface
};

layout(std430, set = 0, binding = 0) readonly buffer PuddleBuffer {
    Puddle puddles[];
};

// Layer 0: the puddle's body (1 centre .. 0 at the texture's edge). Layer 1: tiling noise.
layout(set = 0, binding = 1) uniform sampler2DArray u_Puddle;

layout(location = 0) in vec2 v_Uv;
layout(location = 1) flat in uint v_Index;

// The whole g-buffer, like the particles: albedo (RT0), the puddle's normal (RT1) and the liquid material (RT2). Every
// target blends by its own alpha and the pipeline writes RGB only, so the ground's A channels stay.
layout(location = 0) out vec4 out_RT0;
layout(location = 1) out vec4 out_RT1;
layout(location = 2) out vec4 out_RT2;

// Keep in step with Liquid in Assets/Prototypes/Materials/SurfaceLighting.yml.
const float LIQUID_MATERIAL_ID = 15.0;
// Where the body value crosses the puddle's nominal radius (the quad reaches 1.35 radii: 1 - 1/1.35).
const float EDGE = 0.26;
// How far the noise moves the edge, in body units.
const float WOBBLE = 0.34;

float field(vec2 uv, vec2 seed) {
    float body = texture(u_Puddle, vec3(uv, 0.0)).r;
    // Two reads of the noise at the puddle's own seed: broad lobes and a finer ragged rim.
    float broad = texture(u_Puddle, vec3(uv * 0.55 + seed, 1.0)).r;
    float fine = texture(u_Puddle, vec3(uv * 1.7 + seed.yx * 1.3, 1.0)).r;
    return body + ((broad - 0.5) + (fine - 0.5) * 0.35) * WOBBLE * smoothstep(0.0, 0.5, body + 0.2);
}

// Two directions along the surface; on a level floor they are X and Z.
void plane(vec3 n, out vec3 u, out vec3 v) {
    u = normalize(cross(n, abs(n.z) < 0.9 ? vec3(0.0, 0.0, 1.0) : vec3(-1.0, 0.0, 0.0)));
    v = cross(u, n);
}

void main() {
    Puddle p = puddles[v_Index];
    vec2 seed = p.params.xy;
    float f = field(v_Uv, seed);
    float aa = fwidth(f) * 1.2 + 1e-4;
    float cover = smoothstep(EDGE - aa, EDGE + aa, f);
    if (cover < 0.004) discard;

    // Thicker toward the middle: a little more opaque there, a thin film at the rim.
    float depth = clamp((f - EDGE) / 0.3, 0.0, 1.0);
    float alpha = p.color.a * cover * (0.7 + 0.3 * depth);

    // A flat, mirror-like top with the meniscus rolling down at the rim: the field's slope tilts the normal outward.
    vec2 texel = vec2(1.0 / 256.0);
    float fx = field(v_Uv + vec2(texel.x * 2.0, 0.0), seed) - field(v_Uv - vec2(texel.x * 2.0, 0.0), seed);
    float fz = field(v_Uv + vec2(0.0, texel.y * 2.0), seed) - field(v_Uv - vec2(0.0, texel.y * 2.0), seed);
    float rim = 1.0 - depth;
    vec3 u, v;
    plane(p.normal.xyz, u, v);
    vec3 N = normalize(p.normal.xyz - (u * fx + v * fz) * 6.0 * rim);

    // The material switches to liquid where the puddle is solid (IDs do not blend).
    float solid = step(0.5, cover) * step(0.25, p.color.a);

    out_RT0 = vec4(p.color.rgb, alpha);
    out_RT1 = vec4(N * 0.5 + 0.5, alpha);
    out_RT2 = vec4(p.params.z, p.params.w, LIQUID_MATERIAL_ID / 255.0, solid);
}
