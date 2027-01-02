#version 450

// Procedural 3D-hashed clumped shell-texturing fur fragment shader (zero extra fur textures!).
// Writes directly to the deferred G-Buffer (RT0/RT1/RT2) so fur automatically receives hardware RT shadows,
// GI bounce, sun/lamp PBR, CreaturePaint stripes/spots, and 2-layer mud/blood/water coating!

struct MaterialSlot {
    vec4 colorA;
    vec4 colorB;
    vec4 colorC;
    vec4 params;
    vec4 extra;
};

layout(std430, set = 2, binding = 0) readonly buffer MaterialSlotBuffer {
    MaterialSlot materialSlots[];
};

layout(set = 2, binding = 3) uniform sampler2DArray u_BodyDamage;

layout(push_constant) uniform FurPushConstants {
    mat4 viewProjection;
    vec4 furGeom;    // x = length (m), y = density (strands/m), z = clumpiness (0..1), w = droop (0..1)
    vec4 furShell;   // x = shellIndex (0..N-1), y = shellCount (N), z = thickness (0.25..1.0), w = time (s)
    vec4 furColor;   // rgb = tip color, w = tipMix (0..1)
    vec4 furWind;    // xyz = world wind vector, w = root AO floor (0.15..0.5)
} pc;

layout(location = 0) in vec3 v_WorldPos;
layout(location = 1) in vec3 v_Normal;
layout(location = 2) in vec2 v_UV;
layout(location = 3) in vec4 v_Color;
layout(location = 4) in vec2 v_UV2;
layout(location = 5) flat in vec2 v_TriangleData;
layout(location = 6) flat in uint v_MaterialSlot;
layout(location = 7) flat in uint v_DamageLayer;
layout(location = 8) flat in float v_Glow;
layout(location = 9) in vec3 v_BindPos;
layout(location = 10) in vec3 v_BindNormal;
layout(location = 11) in vec3 v_CombDir;
layout(location = 12) in float v_ShellH;

#include "glow.glsl"

layout(location = 0) out vec4 out_RT0;
layout(location = 1) out vec4 out_RT1;
layout(location = 2) out vec4 out_RT2;

// 4x4 ordered Bayer matrix (0..1) for soft wispy shell-edge feathering without alpha-blending sorting artifacts!
float bayer4x4(ivec2 p) {
    int x = p.x & 3;
    int y = p.y & 3;
    const float m[16] = float[16](
         0.0,  8.0,  2.0, 10.0,
        12.0,  4.0, 14.0,  6.0,
         3.0, 11.0,  1.0,  9.0,
        15.0,  7.0, 13.0,  5.0
    );
    return (m[y * 4 + x] + 0.5) / 16.0;
}

// Fast 3D-to-3D hash for seamless bind-pose fur cells (zero UV seams or clay stretching!)
vec3 hash33(vec3 p3) {
    p3 = fract(p3 * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yxz + 33.33);
    return fract((p3.xxy + p3.yxx) * p3.zyx);
}

// Fast 8-neighbor (2x2x2) 3D Worley/Voronoi nearest site: 100% continuous across cell boundaries & coherent across all shells!
void nearestSite3D(vec3 p, out vec3 bestSite, out vec3 bestRand) {
    vec3 base = floor(p - 0.5);
    float bestD2 = 1e9;
    bestSite = base + 0.5;
    bestRand = vec3(0.5);
    for (int z = 0; z <= 1; z++) {
        for (int y = 0; y <= 1; y++) {
            for (int x = 0; x <= 1; x++) {
                vec3 cell = base + vec3(float(x), float(y), float(z));
                vec3 r = hash33(cell);
                vec3 site = cell + 0.14 + r * 0.72;
                vec3 d = p - site;
                float d2 = dot(d, d);
                if (d2 < bestD2) {
                    bestD2 = d2;
                    bestSite = site;
                    bestRand = r;
                }
            }
        }
    }
}

float patternAt(uint pattern, float size, vec2 place) {
    vec2 cell = place / size;
    if (pattern == 3u) {
        cell.x += 0.5 * mod(floor(cell.y), 2.0);
        float off = length(fract(cell) - 0.5);
        return 1.0 - smoothstep(0.24, 0.34, off);
    }
    float at = pattern == 1u ? cell.y : cell.x;
    return 1.0 - smoothstep(0.20, 0.28, abs(fract(at) - 0.5));
}

void main() {
    float furScale = clamp(v_Color.a, 0.0, 1.0);
    if (furScale <= 0.02) discard;

    // fur_shell.vert already scales extrusion by furScale (localLen = length * furScale),
    // so every shell 0..N-1 spans [0..localLen] cleanly—no double-dividing effH on short-furred limbs!
    float effH = clamp(v_ShellH, 0.0, 1.0);

    float density = max(pc.furGeom.y, 40.0) * mix(1.35, 1.0, furScale);
    float clumpiness = clamp(pc.furGeom.z, 0.0, 1.0);
    float thickness = clamp(pc.furShell.z, 0.25, 1.0);

    // Wet/bloody fur clumps tighter and turns darker/glossier via BodyDamageTextures!
    float wetAmt = 0.0;
    float bloodAmt = 0.0;
    float mudAmt = 0.0;
    if (v_DamageLayer > 0u) {
        vec4 dmg = texture(u_BodyDamage, vec3(v_UV, float(v_DamageLayer)));
        uint packedAmt = uint(dmg.a * 255.0 + 0.5);
        float topAmt = float(packedAmt & 15u) / 15.0;
        uint topId = uint(dmg.b * 255.0 + 0.5) & 15u;
        if (topId == 1u) wetAmt = topAmt;
        else if (topId == 2u) bloodAmt = topAmt;
        else if (topId == 3u) mudAmt = topAmt;
    }
    float effClump = clamp(clumpiness + max(wetAmt, bloodAmt) * 0.28, 0.0, 0.96);

    // 1. Two-scale shell-coherent 3D Voronoi: fine individual hairs grouped inside soft organic macro-clumps!
    float clumpScale = 0.20;
    float clumpFreq = density * clumpScale;
    vec3 clumpSite, clumpRand;
    nearestSite3D(v_BindPos * clumpFreq, clumpSite, clumpRand);

    vec3 strandCoord = v_BindPos * density;
    vec3 strandSite, rand;
    nearestSite3D(strandCoord, strandSite, rand);

    // Pull fine strands gently toward their macro-clump lock peak as height rises -> soft shingled tufts!
    vec3 clumpInStrand = clumpSite / clumpScale;
    vec3 strandAxis = mix(strandSite, clumpInStrand, effH * effClump * 0.58);

    // Varied strand lengths (dense plush undercoat + wispy longer guard hairs)
    float hairHeight = mix(0.28, 1.0, mix(rand.x, clumpRand.x, effClump * 0.58));
    if (effH > hairHeight) discard;

    // Project offset into bind-pose tangent plane so strands stay smooth cylindrical fibers at any pose!
    vec3 bN = normalize(v_BindNormal);
    vec3 off3 = strandCoord - strandAxis;
    vec3 offTan = off3 - bN * dot(off3, bN);
    float radialDist = length(offTan) * 1.90;

    vec3 N = normalize(v_Normal);
    vec3 combDir = normalize(v_CombDir);
    vec3 V = normalize(-v_WorldPos); // worldPos is camera-relative!
    float ndv = abs(dot(N, V));

    // Soft feathered strand coverage + per-shell Bayer dithering (dissolves shell slicing into silky RDR2-style fuzz!)
    float hNorm = clamp(effH / max(hairHeight, 0.05), 0.0, 1.0);
    float grazingBoost = mix(1.0, 1.42, pow(1.0 - ndv, 2.0));
    float taper = pow(max(1.0 - hNorm, 0.0), 0.68);
    float maxRadius = thickness * taper * grazingBoost;
    if (radialDist > maxRadius * 1.18) discard;

    float radialCov = smoothstep(maxRadius * 1.18, maxRadius * 0.42, radialDist);
    float tipCov = smoothstep(hairHeight, hairHeight * 0.72, effH);
    float coverage = radialCov * tipCov;
    // Offset Bayer pattern per shell layer so consecutive shells interleave softly instead of stacking into rings!
    int shellIdx = int(pc.furShell.x + 0.5);
    float dither = bayer4x4(ivec2(gl_FragCoord.xy) + ivec2(shellIdx * 3, shellIdx * 5));
    if (coverage < dither) discard;

    // 2. Base color (carries CreaturePaint stripes/spots/bands + MaterialSlot color all the way up each fur lock!)
    vec3 baseCol = v_Color.rgb;
    if (v_MaterialSlot > 0u) {
        MaterialSlot m = materialSlots[v_MaterialSlot - 1u];
        if (v_TriangleData.y >= 8388608.0) {
            uint code = uint(v_TriangleData.y + 0.5);
            float size = 0.01 * pow(50.0, float((code >> 12) & 511u) / 511.0);
            uint pat = (code >> 21) & 3u;
            vec3 over = vec3((code >> 8) & 15u, (code >> 4) & 15u, code & 15u) / 15.0;
            float amt = pat == 0u ? 0.0 : patternAt(pat, size, v_UV2);
            baseCol = mix(v_Color.rgb, over * over, amt);
        } else {
            baseCol = m.colorA.rgb * v_Color.rgb;
        }
    }

    // Subtle organic fiber pigment variation + sunlit tips + deep plush undercoat AO!
    float toneVar = 0.84 + 0.32 * mix(rand.y, clumpRand.y, 0.55);
    vec3 tipTarget = mix(baseCol * 1.32, pc.furColor.rgb, pc.furColor.w);
    vec3 albedo = mix(baseCol, tipTarget, smoothstep(0.22, 0.96, effH)) * toneVar;
    float rootAo = mix(pc.furWind.w * 0.72, 1.06, pow(effH, 0.78));
    albedo *= rootAo;

    // Overgrowth-style velvet grazing rim translucency: catches soft warm backlight along outer fur silhouettes!
    float rim = pow(1.0 - ndv, 2.3) * smoothstep(0.18, 0.95, effH);
    albedo += mix(baseCol * 1.25, pc.furColor.rgb, 0.55) * (rim * 0.38);

    // Soft wrapped fur normal: blends gently toward combed flow + tiny radial relief (no harsh faceted spike shadows!)
    vec3 radialDir = length(offTan) > 1e-4 ? normalize(offTan) : combDir;
    vec3 furN = normalize(N + combDir * (0.16 * effH) + radialDir * (0.16 * (0.3 + 0.7 * effH)));

    // Silky velvet coat roughness + grazing sheen; wet/bloody fur darkens & turns glossy
    float roughness = mix(0.86, 0.56, effH);
    float specular = mix(0.22, 0.48, effH);
    if (mudAmt > 0.05) {
        albedo = mix(albedo, vec3(0.14, 0.10, 0.06), mudAmt * 0.82);
        roughness = mix(roughness, 0.90, mudAmt);
    }
    if (bloodAmt > 0.05) {
        albedo = mix(albedo, vec3(0.24, 0.015, 0.015), bloodAmt * 0.88);
        roughness = mix(roughness, 0.22, bloodAmt);
        specular = mix(specular, 0.72, bloodAmt);
    }
    if (wetAmt > 0.05) {
        albedo *= mix(1.0, 0.62, wetAmt);
        roughness = mix(roughness, 0.24, wetAmt);
        specular = mix(specular, 0.70, wetAmt);
    }

    // Cloth/velvet material ID (1 = Cloth in SurfaceLighting.yml) with grazing sheen via viewRoughness
    out_RT0 = vec4(clamp(albedo, 0.0, 1.0), GlowCode(v_Glow));
    out_RT1 = vec4(furN * 0.5 + 0.5, 0.25);
    out_RT2 = vec4(roughness, specular, 1.0 / 255.0, 0.30 * effH);
}
