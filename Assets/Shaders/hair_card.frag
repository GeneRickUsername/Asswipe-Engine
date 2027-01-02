#version 450

// Zero-texture procedural hair-card fragment shader (Sphere-Normal Transfer + Kajiya-Kay / Marschner dual-lobe sheen).
// Uses crisp, cohesive multi-strand tapered locks (NO grainy Bayer salt-and-pepper frizz!) with clean tapered lock tips,
// rich strand-to-strand melanin grooves, and a silky Kajiya-Kay horizontal highlight band!

layout(push_constant) uniform HairPushConstants {
    mat4 viewProjection;
    vec4 hairRootColor; // rgb = root linear RGB, w = curl amplitude
    vec4 hairTipColor;  // rgb = tip linear RGB, w = time (s)
    vec4 hairWind;      // xyz = world wind vector, w = sheen strength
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

    // Gentle cohesive wave along the lock
    float wave = sin(v * 5.2 + seed * 6.28318) * (0.014 + 0.032 * curl) * v;
    float uW = clamp(u + wave, 0.0, 1.0);

    // Smooth pointed-lock silhouette: solid cohesive hair body from root to 72%, cleanly splitting into tapered lock tips!
    float edgeDist = abs(u - 0.5) * 2.0; // 0 center -> 1 edge
    const float STRANDS = 14.0;
    float sx = uW * STRANDS;
    float sid = floor(sx);
    float sf = fract(sx);

    float r0 = hash12(vec2(sid, seed * 97.3));
    float r1 = hash12(vec2(sid + 17.1, seed * 53.7));
    float r2 = hash12(vec2(sid + 41.9, seed * 131.1));

    // Cohesive pointed lock envelope (longest in center, tapering gracefully along the edges so cards never look boxy!)
    float lockTip = mix(1.0, 0.42, pow(edgeDist, 1.65)) * mix(0.84, 1.0, r0);
    if (v > lockTip) discard;

    // Fine sculpted hair-fiber grooves (continuous silky ridges across the lock, splitting cleanly near the very tip!)
    float fiberWave = 0.5 + 0.5 * cos((sf - 0.5) * 6.28318);
    float fineStrands = 0.5 + 0.5 * sin(uW * 78.0 + seed * 19.0 + v * 4.0);
    float tipSplit = smoothstep(lockTip - 0.24, lockTip, v);
    if (tipSplit > 0.05 && fiberWave < tipSplit * 0.85) discard;

    // Keep sphere-transferred volumetric dome normal intact (flipped cleanly on backfaces)
    vec3 N = normalize(v_Normal);
    if (!gl_FrontFacing) N = -N;
    vec3 T = normalize(v_FlowDir);
    vec3 V = normalize(-v_WorldPos);
    float ndv = abs(dot(N, V));

    // Rich root-to-tip melanin gradient + crisp individual hair-fiber luminance grooves + deep crown/nape AO!
    vec3 baseHair = mix(pc.hairRootColor.rgb, pc.hairTipColor.rgb, smoothstep(0.18, 0.92, v));
    float fiberShade = mix(0.68, 1.18, fiberWave * 0.72 + fineStrands * 0.28) * (0.86 + 0.28 * r2);
    vec3 albedo = baseHair * v_Color.rgb * fiberShade * v_CardMeta.y;

    // Kajiya-Kay / Marschner dual-lobe shifted specular sheen + subtle warm backlit rim!
    // Primary cuticle reflection (R) shifted slightly toward tips + colored secondary (TRT) band!
    vec3 tPrimary = normalize(T + N * (0.14 + 0.12 * (r1 - 0.5)));
    vec3 tSecondary = normalize(T - N * 0.18);
    float sinP = sqrt(max(0.0, 1.0 - dot(tPrimary, V) * dot(tPrimary, V)));
    float sinS = sqrt(max(0.0, 1.0 - dot(tSecondary, V) * dot(tSecondary, V)));
    float haloP = pow(sinP, 18.0) * 0.14;
    float haloS = pow(sinS, 7.0) * 0.10;
    float rim = pow(1.0 - ndv, 2.6) * smoothstep(0.10, 0.88, v) * 0.18;
    float sheen = clamp(pc.hairWind.w, 0.0, 1.5);
    albedo += (vec3(0.96, 0.92, 0.86) * haloP + pc.hairTipColor.rgb * 1.5 * (haloS + rim)) * sheen;

    // Very subtle normal perturbation along fibers so sphere-transferred dome lighting stays silky smooth!
    vec3 sideDir = normalize(cross(N, T) + vec3(1e-4));
    vec3 hairN = normalize(N + sideDir * ((sf - 0.5) * 0.16));

    // Silky hair roughness (smooth glossy band along hair shaft)
    float roughness = mix(0.56, 0.36, fiberWave);
    float specular = mix(0.36, 0.64, fiberWave);

    out_RT0 = vec4(clamp(albedo, 0.0, 1.0), GlowCode(v_Glow));
    out_RT1 = vec4(hairN * 0.5 + 0.5, 0.25);
    out_RT2 = vec4(roughness, specular, 1.0 / 255.0, 0.26);
}
