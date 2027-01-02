#version 450

// Pass 2 of Scheuermann's Dual-Pass Pre-TAA Hair Rendering (Forward Alpha-Blended Soft Hair Skirt + True Kajiya-Kay / Marschner!).
// Renders directly into linear HDR (R16G16B16A16Sfloat) with smooth hardware alpha blending (SrcAlpha / OneMinusSrcAlpha),
// Backfaces first then Frontfaces, DepthTest=GreaterOrEqual, DepthWrite=false -> ZERO TAA, ZERO Bayer dots, ZERO glass blades!

#define PROBE_LIGHT 4
#define PROBE_TABLE 9
#define PROBE_PLACES 10
#define PROBE_TRUST 14
#include "probes.glsl"

#define SKY_PARAMS 11
#define SKY_TRANSMITTANCE 12
#define SKY_VIEW 13
#include "sky.glsl"

struct DirectLight {
    vec4 position;      // xyz: world position, w: type (0=Dir, 1=Point, 2=Spot)
    vec4 direction;     // xyz: forward direction, w: range
    vec4 color;         // rgb: color, a: intensity
    mat4 lightViewProj;
    vec4 params;        // x: innerCone, y: outerCone
};

layout(std430, set = 0, binding = 5) readonly buffer LightBuffer {
    DirectLight lights[];
} u_LightBuffer;

layout(set = 0, binding = 6) uniform LightCounts {
    uint activeProbeCount;
    uint activeLightCount;
} u_Counts;

layout(push_constant) uniform HairPushConstants {
    mat4 viewProjection;
    vec4 hairRootColor; // rgb = root linear RGB, w = curl amplitude
    vec4 hairTipColor;  // rgb = tip linear RGB, w = time (s)
    vec4 hairWind;      // xyz = world wind vector, w = sheen strength
    vec4 hairCamera;    // xyz = world camera position, w = pre-exposure scale
} pc;

layout(location = 0) in vec3 v_WorldPos; // camera-relative position (fromCamera)
layout(location = 1) in vec3 v_Normal;
layout(location = 2) in vec2 v_UV;
layout(location = 3) in vec4 v_Color;
layout(location = 4) in vec2 v_CardMeta; // x = cardSeed (<0 for scalp cap), y = rootAo
layout(location = 5) in vec3 v_FlowDir;
layout(location = 6) flat in float v_Glow;

layout(location = 0) out vec4 out_Color;

float hash12(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float RangeFalloff(float dist, float range) {
    float x = dist / max(range, 1e-4);
    float window = clamp(1.0 - x * x * x * x, 0.0, 1.0);
    return window * window / (1.0 + 0.09 * dist + 0.032 * dist * dist);
}

// Kajiya-Kay cylindrical strand specular: pow(sin(T, H), p)
float KajiyaSpecular(vec3 T, vec3 H, float power) {
    float dotTH = dot(T, H);
    float sinTH = sqrt(max(0.0, 1.0 - dotTH * dotTH));
    float dirAtten = smoothstep(-1.0, 0.0, dotTH);
    return dirAtten * pow(sinTH, power);
}

void main() {
    float u = clamp(v_UV.x, 0.0, 1.0);
    float v = clamp(v_UV.y, 0.0, 1.0);
    float seed = v_CardMeta.x;
    float curl = clamp(pc.hairRootColor.w, 0.0, 1.0);

    bool isCap = seed < 0.0;
    float alpha = 0.0;
    float shiftNoise = 0.0;
    float fiberShade = 1.0;

    if (isCap) {
        // Feathered scalp hairline transition (soft alpha fade right into the forehead/temples!)
        float hairlineFade = 1.0 - smoothstep(0.32, 0.96, v);
        float fine = 0.5 + 0.5 * sin(u * 130.0 + v * 14.0);
        alpha = hairlineFade * mix(0.68, 1.0, fine);
        fiberShade = mix(0.76, 1.04, fine);
    } else {
        float wave = sin(v * 5.8 + seed * 6.28318) * (0.015 + 0.030 * curl) * v;
        float uW = clamp(u + wave, 0.0, 1.0);
        float edgeDist = abs(u - 0.5) * 2.0;
        float edgeEnv = 1.0 - smoothstep(0.58, 1.0, edgeDist);

        // 18 independent staggered fine hair strands fading softly to feathery wispy tips!
        const float STRANDS = 18.0;
        float sx = uW * STRANDS;
        float sid = floor(sx);
        float sf = fract(sx);

        float r0 = hash12(vec2(sid, seed * 97.3));
        float r1 = hash12(vec2(sid + 17.1, seed * 53.7));
        float r2 = hash12(vec2(sid + 41.9, seed * 131.1));

        float strandLen = mix(0.50, 1.0, r0) * mix(1.0, 0.80, edgeDist * edgeDist);
        float strandCenter = 0.28 + 0.44 * r1;
        float strandDist = abs(sf - strandCenter) * 2.0;
        float tipT = clamp(v / max(strandLen, 0.1), 0.0, 1.0);
        float strandW = mix(1.08, 0.22, pow(tipT, 0.85)) * (0.78 + 0.34 * r2);

        float strandMask = smoothstep(strandW * 1.15, strandW * 0.20, strandDist);
        float tipMask = 1.0 - smoothstep(strandLen - 0.28, strandLen, v);
        float rootFill = (1.0 - smoothstep(0.08, 0.32, v)) * 0.88;
        alpha = max(rootFill, strandMask) * edgeEnv * tipMask;

        // Subtle secondary micro-strands so close-up cards look like bundled individual hairs!
        float micro = 0.5 + 0.5 * sin(uW * 110.0 + r1 * 6.283 + v * 6.0);
        fiberShade = mix(0.68, 1.18, strandMask * 0.55 + micro * 0.25 + r2 * 0.20);
        shiftNoise = (r1 - 0.5) * 0.28 + (micro - 0.5) * 0.10;
    }

    if (alpha <= 0.02) discard;

    vec3 N = normalize(v_Normal);
    if (!gl_FrontFacing) N = -N;
    vec3 T = normalize(v_FlowDir);
    vec3 fromCamera = v_WorldPos;
    vec3 worldPos = pc.hairCamera.xyz + fromCamera;
    vec3 V = normalize(-fromCamera);

    // Rich root-to-tip melanin gradient + deep inner-layer AO
    vec3 hairCol = mix(pc.hairRootColor.rgb, pc.hairTipColor.rgb, smoothstep(0.18, 0.92, v))
                 * v_Color.rgb * fiberShade * v_CardMeta.y;

    // Two shifted tangents for Marschner-inspired R (primary cuticle) & TRT (secondary colored scatter) lobes!
    vec3 tR   = normalize(T + N * (0.08 + shiftNoise));
    vec3 tTRT = normalize(T + N * (-0.16 + shiftNoise * 0.7));

    // Exact engine ambient (matches deferred_lighting.frag: sky hemisphere + bounced probes!)
    vec3 ambient = vec3(0.20, 0.23, 0.28);
    if (u_ProbePlaces.skyLight.a > 0.5) {
        ambient = u_ProbePlaces.skyLight.rgb * mix(0.18, 0.72, clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
    }
    vec3 bounced;
    if (u_ProbePlaces.look.y > 0.5) {
        float known = ProbeLight(worldPos, N, bounced);
        ambient = mix(ambient, bounced / PI, known);
    }
    vec3 totalLight = hairCol * ambient;

    float sheen = clamp(pc.hairWind.w, 0.0, 1.5);
    uint lightCount = min(u_Counts.activeLightCount, 16u);
    for (uint i = 0u; i < lightCount; i++) {
        DirectLight dl = u_LightBuffer.lights[i];
        float intensity = dl.color.a;
        if (intensity <= 1e-4) continue;

        uint lightType = uint(dl.position.w + 0.5);
        vec3 L;
        float atten = 1.0;
        if (lightType == 0u) {
            // Directional light (sun/moon/studio key)
            L = normalize(-dl.direction.xyz);
        } else {
            // Point / Spot light (world-space)
            vec3 toL = dl.position.xyz - worldPos;
            float dist = length(toL);
            float range = max(dl.direction.w, 0.1);
            if (dist >= range) continue;
            L = toL / max(dist, 1e-4);
            atten = RangeFalloff(dist, range);
            if (lightType == 2u) {
                float theta = dot(-L, normalize(dl.direction.xyz));
                float eps = max(dl.params.x - dl.params.y, 1e-4);
                atten *= clamp((theta - dl.params.y) / eps, 0.0, 1.0);
            }
        }

        vec3 radiance = dl.color.rgb * intensity * atten;
        if (lightType == 0u && u_Air.sunLight.a > 0.5) {
            vec3 fromCentre = u_Air.camera.xyz + fromCamera;
            float r = length(fromCentre);
            radiance *= SunThroughAir(r, dot(fromCentre / max(r, 1.0), L));
        }

        vec3 H = normalize(L + V);

        // 1. Soft wrapped diffuse (hair scatters light softly around the skull dome)
        float wrapDiff = clamp((dot(N, L) + 0.42) / 1.42, 0.0, 1.0);
        // 2. Marschner R (primary neutral cuticle glint, tight & silky—NEVER glass!)
        float specR = KajiyaSpecular(tR, H, 72.0) * 0.14 * sheen * wrapDiff;
        // 3. Marschner TRT (warm hair-colored secondary sheen shifted toward roots!)
        float specTRT = KajiyaSpecular(tTRT, H, 20.0) * 0.30 * sheen * wrapDiff;
        // 4. Marschner TT (warm golden backlighting when sun is behind the hair!)
        float backLit = pow(clamp(dot(V, -L), 0.0, 1.0), 3.5) * smoothstep(0.15, 0.90, v) * 0.32;

        totalLight += radiance * (hairCol * (wrapDiff * 0.88 + backLit) + vec3(0.95, 0.92, 0.88) * specR + pc.hairTipColor.rgb * specTRT);
    }

    if (any(isnan(totalLight)) || any(isinf(totalLight))) totalLight = vec3(0.0);
    float exposure = pc.hairCamera.w > 1e-4 ? pc.hairCamera.w : 1.0;
    out_Color = vec4(totalLight * exposure, alpha);
}
