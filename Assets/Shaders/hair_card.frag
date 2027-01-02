#version 450

// Pass 1 of Scheuermann's Dual-Pass Pre-TAA Hair Rendering (Deferred G-Buffer Opaque Core).
// Writes ONLY the dense opaque inner core of each hair strand/scalp cap (alpha >= 0.72) with matte/natural
// roughness (0.78..0.88) and low isotropic specular (0.14) so deferred GGX NEVER turns hair into shiny glass!
// Pass 2 (hair_card_soft.frag) draws the silky alpha-blended wispy strands + true Kajiya-Kay/Marschner specular on top!

layout(push_constant) uniform HairPushConstants {
    mat4 viewProjection;
    vec4 hairRootColor; // rgb = root linear RGB, w = curl amplitude
    vec4 hairTipColor;  // rgb = tip linear RGB, w = time (s)
    vec4 hairWind;      // xyz = world wind vector, w = sheen strength
    vec4 hairAmbient;   // rgb = scene ambient fallback, w = pre-exposure scale
} pc;

layout(location = 0) in vec3 v_WorldPos;
layout(location = 1) in vec3 v_Normal;
layout(location = 2) in vec2 v_UV;
layout(location = 3) in vec4 v_Color;
layout(location = 4) in vec2 v_CardMeta; // x = cardSeed, y = rootAo
layout(location = 5) in vec3 v_FlowDir;
layout(location = 6) flat in float v_Glow;

#include "glow.glsl"

layout(location = 0) out vec4 out_RT0;
layout(location = 1) out vec4 out_RT1;
layout(location = 2) out vec4 out_RT2;

float hash12(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

void main() {
    float u = clamp(v_UV.x, 0.0, 1.0);
    float v = clamp(v_UV.y, 0.0, 1.0);
    float seed = v_CardMeta.x;
    float curl = clamp(pc.hairRootColor.w, 0.0, 1.0);

    // Scalp under-cap (seed < 0.0) only renders opaque core away from the feathered hairline edge (v < 0.65)
    bool isCap = seed < 0.0;
    float alpha;
    float fiberShade;
    float sf = 0.5;

    if (isCap) {
        float hairlineFade = 1.0 - smoothstep(0.45, 0.85, v);
        alpha = hairlineFade;
        float fine = 0.5 + 0.5 * sin(u * 120.0 + v * 12.0);
        fiberShade = mix(0.76, 1.04, fine);
    } else {
        float wave = sin(v * 5.8 + seed * 6.28318) * (0.015 + 0.030 * curl) * v;
        float uW = clamp(u + wave, 0.0, 1.0);
        float edgeDist = abs(u - 0.5) * 2.0;
        float edgeEnv = 1.0 - smoothstep(0.62, 1.0, edgeDist);

        // 18 independent staggered fine hair strands (NO giant single triangle cut!)
        const float STRANDS = 18.0;
        float sx = uW * STRANDS;
        float sid = floor(sx);
        sf = fract(sx);

        float r0 = hash12(vec2(sid, seed * 97.3));
        float r1 = hash12(vec2(sid + 17.1, seed * 53.7));
        float r2 = hash12(vec2(sid + 41.9, seed * 131.1));

        // Each strand ends at its own natural staggered length (0.48..1.0)
        float strandLen = mix(0.48, 1.0, r0) * mix(1.0, 0.78, edgeDist * edgeDist);
        float strandCenter = 0.28 + 0.44 * r1;
        float strandDist = abs(sf - strandCenter) * 2.0;
        float tipT = clamp(v / max(strandLen, 0.1), 0.0, 1.0);
        float strandW = mix(1.05, 0.20, pow(tipT, 0.85)) * (0.78 + 0.34 * r2);

        float strandMask = smoothstep(strandW * 1.1, strandW * 0.25, strandDist);
        float tipMask = 1.0 - smoothstep(strandLen - 0.24, strandLen, v);
        float rootFill = (1.0 - smoothstep(0.08, 0.30, v)) * 0.90;
        alpha = max(rootFill, strandMask) * edgeEnv * tipMask;
        fiberShade = mix(0.70, 1.15, strandMask * 0.65 + r2 * 0.35);
    }

    // Strict opaque core cutoff: all soft feathery edges & wispy tips are drawn smoothly in Pass 2!
    if (alpha < 0.72) discard;

    vec3 N = normalize(v_Normal);
    if (!gl_FrontFacing) N = -N;
    vec3 T = normalize(v_FlowDir);

    vec3 baseHair = mix(pc.hairRootColor.rgb, pc.hairTipColor.rgb, smoothstep(0.20, 0.90, v));
    vec3 albedo = baseHair * v_Color.rgb * fiberShade * v_CardMeta.y;

    vec3 sideDir = normalize(cross(N, T) + vec3(1e-4));
    vec3 hairN = normalize(N + sideDir * ((sf - 0.5) * 0.12));

    // High matte-silky roughness + low isotropic specular -> ZERO glass/plastic reflections from deferred GGX!
    out_RT0 = vec4(clamp(albedo, 0.0, 1.0), GlowCode(v_Glow));
    out_RT1 = vec4(hairN * 0.5 + 0.5, 0.08);
    out_RT2 = vec4(0.84, 0.14, 1.0 / 255.0, 0.08);
}
