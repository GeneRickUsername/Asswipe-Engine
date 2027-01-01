#version 450

// The surface of the sea, into the g-buffer: the reflections and the lamps' glints come from there like those of anything shiny.
#include "ocean.glsl"

layout(location = 0) in vec3 v_Offset;
layout(location = 1) in vec3 v_Up;
layout(location = 2) in vec3 v_FromEye;
layout(location = 3) flat in uint v_Sea;
layout(location = 4) in float v_Crash;

layout(location = 0) out vec4 outAlbedo;
layout(location = 1) out vec4 outNormal;
layout(location = 2) out vec4 outMaterial;

const float WATER = 14.0 / 255.0;         // SurfaceLighting.yml
const vec3 FOAM = vec3(0.84, 0.88, 0.90);
const float SHORE = 1.6, SHORE_FOAM = 0.85; // how deep the surf/swash foam at the shore goes (m), and how thick it is
const float LEVELS = 6.0;                 // mips after which hardly any slope is left

const float DRIFTS = 8.0;                 // seconds that a streak goes with the current before it fades (as in GpuSea.cs)
const float STREAKS = 24.0;               // patches of foam across a tile of the second size
const float STREAKS_REACH = 400.0;        // m

vec2 Hash22(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.xx + p3.yz) * p3.zy);
}

// Cellular Voronoi ridge distance: 0 at thin lacy cell walls, 1 at bubble centers.
float FoamCells(vec2 p) {
    vec2 cell = floor(p), f = fract(p);
    float d1 = 8.0, d2 = 8.0;
    for (int y = -1; y <= 1; y++) {
        for (int x = -1; x <= 1; x++) {
            vec2 g = vec2(float(x), float(y));
            vec2 o = Hash22(cell + g);
            vec2 r = g + o - f;
            float d = dot(r, r);
            if (d < d1) { d2 = d1; d1 = d; }
            else if (d < d2) { d2 = d; }
        }
    }
    return sqrt(d2) - sqrt(d1);
}

// Dominant triplanar axis for high-frequency isotropic foam/streaks (avoids 3x redundant Voronoi loops!).
int DominantSide(vec3 weights) {
    if (weights.y >= weights.x && weights.y >= weights.z) return 1;
    return weights.x >= weights.z ? 0 : 2;
}

// Multi-octave lacy sea foam breakup: single dominant axis + 1 Voronoi octave (6x faster than 3-axis 2-octave!).
float LacyFoam(Sea sea, vec3 n, vec3 weights, float rawMask, float away) {
    if (rawMask <= 0.01) return 0.0;
    float detailFade = 1.0 - smoothstep(45.0, 180.0, away);
    if (detailFade <= 0.01) return smoothstep(0.15, 0.9, rawMask) * 0.85;
    float t = sea.cascade[1].z;
    vec3 u, v;
    Axes(DominantSide(weights), n, u, v);
    vec2 p = InTile(sea, 0, DominantSide(weights), v_Offset, u, v) * 28.0 + vec2(t * 0.07, -t * 0.05);
    // Coarse cellular web (bright on ridges where FoamCells is near 0)
    float c1 = 1.0 - smoothstep(0.02, 0.28, FoamCells(p));
    // Cheap micro-bubble modulation up close (avoids a second 9-tap Voronoi loop!)
    float micro = 0.5 + 0.5 * Hash22(floor(p * 3.5)).x;
    float pattern = clamp(c1 * 0.78 + micro * 0.34, 0.0, 1.0);
    // Thin foam (rawMask ~0.2..0.5) shows crisp lacy webs; heavy breaking crests stay frothy without clipping to flat white.
    float lacy = smoothstep(1.0 - rawMask * 1.15, 1.0 - rawMask * 0.45 + 0.12, pattern);
    float solidCore = smoothstep(0.74, 1.0, rawMask) * 0.78;
    float shaped = max(lacy * clamp(rawMask * 1.25, 0.0, 0.92), solidCore);
    return mix(rawMask * 0.80, shaped, detailFade);
}

float FlowHash(vec2 cell) {
    cell = mod(cell, STREAKS);
    return Hash22(cell).x;
}
// Smooth patches that repeat with the tile.
float FlowNoise(vec2 p) {
    vec2 cell = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(FlowHash(cell), FlowHash(cell + vec2(1.0, 0.0)), f.x), mix(FlowHash(cell + vec2(0.0, 1.0)), FlowHash(cell + vec2(1.0, 1.0)), f.x), f.y);
}

// Foam that a current carries along (dominant axis, capped to 220 m for fast open-ocean shading).
float Streaks(Sea sea, vec3 n, vec3 weights, float away) {
    if (away >= 220.0) return 0.0;
    vec3 flow = texture(u_Flow, n).xyz, u, v;
    float strength = min(length(flow) * sea.cascade[2].z, 1.0) * (1.0 - smoothstep(110.0, 220.0, away));
    if (strength < 0.01) return 0.0;
    int side = DominantSide(weights);
    Axes(side, n, u, v);
    vec2 at = InTile(sea, 1, side, v_Offset, u, v) * STREAKS, goes = vec2(dot(flow, u), dot(flow, v)) * DRIFTS / sea.tile[1].w * STREAKS;
    float sum = 0.0;
    for (int k = 0; k < 2; k++) {
        float age = fract(sea.cascade[1].z / DRIFTS + float(k) * 0.5);
        vec2 p = at - goes * (age - 0.5) + float(k) * 7.0;
        float thick = FlowNoise(p) * 0.65 + FlowNoise(p * 3.0) * 0.35;
        sum += smoothstep(0.55, 0.8, thick) * (1.0 - abs(2.0 * age - 1.0));
    }
    return sum * strength;
}

void main() {
    Sea sea = seas[v_Sea];
    vec3 n = normalize(v_Up), dx = dFdx(v_Offset), dy = dFdy(v_Offset);
    float depth = texture(u_Depth, n).r, away = length(v_FromEye);
    if (depth < -sea.cascade[0].z) discard; // or cellars would be flooded

    vec3 weights = Sides(n), rise = vec3(0.0), u, v;
    float squeezed = 0.0, lost = 0.0, small = max(min(length(dx), length(dy)), 1e-6);
    float kept[3];
    for (int c = 0; c < 3; c++) {
        kept[c] = Kept(sea, c, depth, away);
        // What is too small or too far to be seen as waves makes the water rougher instead.
        float seen = kept[c] * kept[c] * (1.0 - clamp(log2(small * POINTS / sea.tile[c].w) / LEVELS, 0.0, 1.0));
        lost += sea.cascade[c].y * max(tanh(sea.cascade[c].x * max(depth, 0.0)) - seen, 0.0);
    }
    if (away < sea.look.y) {
        // Exaggerate real base-wave slope & Jacobian pinch where waves shoal against terrain.
        float shoalBoost = 1.0 + 0.85 * clamp(v_Crash, 0.0, 1.0);
        for (int side = 0; side < 3; side++) {
            if (weights[side] <= 0.0) continue;
            Axes(side, n, u, v);
            vec4 wave = vec4(0.0);
            for (int c = 0; c < 3; c++) {
                float wide = sea.tile[c].w;
                float k = (c < 2) ? max(kept[c], v_Crash * 0.55) : kept[c];
                wave += textureGrad(u_Slope, vec3(InTile(sea, c, side, v_Offset, u, v), float(c)), vec2(dot(dx, u), dot(dx, v)) / wide, vec2(dot(dy, u), dot(dy, v)) / wide) * k;
            }
            vec2 width = 1.0 + wave.zw * (sea.look.x * shoalBoost), slope = (wave.xy * shoalBoost) / max(width, 0.2);
            rise += (u * slope.x + v * slope.y) * weights[side];
            squeezed += width.x * width.y * weights[side] * weights[side];
        }
    } else squeezed = 1.0;

    // Local 2D shallow-water wake ripples, wake churn foam, and local wind cat's-paws!
    float localChurn = 0.0;
    float windRoughBoost = 0.0;
    vec2 lSeaUv, lWindUv;
    float lSeaFade, lWindFade;
    if (away < 42.0 && LocalSeaUv(n, sea.east.w, lSeaUv, lSeaFade)) {
        const float invG = 1.0 / 128.0;
        float dxM = max(u_Fluid.seaAnchorAndSize.w * invG, 0.1);
        vec4 sC = textureLod(u_LocalSea, lSeaUv, 0.0);
        float hL = textureLod(u_LocalSea, lSeaUv - vec2(invG, 0.0), 0.0).r;
        float hR = textureLod(u_LocalSea, lSeaUv + vec2(invG, 0.0), 0.0).r;
        float hD = textureLod(u_LocalSea, lSeaUv - vec2(0.0, invG), 0.0).r;
        float hU = textureLod(u_LocalSea, lSeaUv + vec2(0.0, invG), 0.0).r;
        float dHu = (hR - hL) / (2.0 * dxM);
        float dHv = (hU - hD) / (2.0 * dxM);
        rise += (u_Fluid.tanU.xyz * dHu + u_Fluid.tanV.xyz * dHv) * (1.85 * lSeaFade);
        localChurn = clamp(sC.b * lSeaFade, 0.0, 0.90);
    }
    if (away < 110.0 && LocalWindUv(n, sea.east.w, lWindUv, lWindFade)) {
        float gustTurb = textureLod(u_LocalWind, lWindUv, 0.0).b;
        // Visible wind cat's-paws: gusty patches subtly roughen capillary ripples across bays
        windRoughBoost = clamp((gustTurb - 0.32) * 0.10, 0.0, 0.075) * lWindFade;
    }

    vec2 eyeSea = textureLod(u_Depth, sea.up.xyz, 0.0).rg;
    float eyeOver = sea.up.w - eyeSea.g;
    bool eyeUnderwater = eyeOver < 0.0 && eyeSea.r > 0.0;
    vec3 normal = normalize(n - rise + n * dot(rise, n));
    if (dot(normal, v_FromEye) > 0.0) normal = eyeUnderwater ? -normal : normalize(normal - v_FromEye * dot(normal, v_FromEye) / (away * away) * 1.02);

    // Foam comes from real Jacobian breaking crests, exaggerated base waves crashing onto terrain (v_Crash),
    // local wake/splash churn (LocalFluidPass), and a thin waterline contact edge modulated by real wave impact.
    float crestRaw = smoothstep(sea.deep.w, sea.shallow.w, squeezed);
    float crashFoam = smoothstep(0.12, 0.78, v_Crash) * 0.92;
    float contactEdge = (1.0 - smoothstep(0.0, 0.45, max(depth, 0.0))) * smoothstep(-0.35, 0.04, depth) * (0.18 + 0.72 * v_Crash);
    float baseFoam = max(max(crestRaw, max(crashFoam, contactEdge)), localChurn);
    float rawFoam = clamp(baseFoam > 0.78 ? baseFoam : max(baseFoam, Streaks(sea, n, weights, away)), 0.0, 1.0);
    float foam = LacyFoam(sea, n, weights, rawFoam, away);

    vec3 color = mix(sea.shallow.rgb, sea.deep.rgb, 1.0 - exp(-max(depth, 0.0) / sea.look.w));
    float smooth_ = sea.look.z * sea.look.z, roughness = min(pow(smooth_ * smooth_ + lost, 0.25) + windRoughBoost, 0.34);
    bool clear = sea.grid.z == 1u;
    outAlbedo = vec4(mix(clear ? vec3(0.0) : color, FOAM, foam), 1.0);
    outNormal = vec4(Turn(sea.turn, normal) * 0.5 + 0.5, 0.0);
    // The last says that sea.comp adds what is behind it. From below that has what is mirrored, too.
    outMaterial = vec4(clamp(mix(roughness, 0.9, foam), 0.04, 1.0), clear && eyeUnderwater ? 0.0 : 0.5, WATER, clear ? 1.0 : 0.0);
}
