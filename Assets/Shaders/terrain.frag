#version 450

// Terrain has zero discard statements: enforce hardware Early-Z so ground behind buildings/cobbles is rejected before shading!
layout(early_fragment_tests) in;

layout(location = 0) in vec3 fragNormal;
layout(location = 1) in vec3 fragClimate;
layout(location = 2) in vec3 fragTexturePos;
layout(location = 3) flat in vec3 fragUp;
layout(location = 4) flat in uint fragBiomeOffset;
layout(location = 5) flat in uint fragBiomeCount;
layout(location = 6) flat in float fragSeaLevel;
layout(location = 7) flat in vec4 fragTurn; // everything else is along the planet's axes
layout(location = 8) flat in float fragSeaDrawn; // 0: below the sea the ground is painted as water
layout(location = 9) in vec3 fragRelPos;
layout(location = 10) in vec3 fragPlanetPos;
layout(location = 11) flat in uvec2 fragInteractInfo;
layout(location = 12) flat in float fragRelief;
layout(location = 13) in vec2 fragMacro;

vec3 Turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }
vec3 TurnInv(vec4 q, vec3 v) { return Turn(vec4(-q.xyz, q.w), v); }

#include "pom.glsl"
#define INTERACTION_HASH_BINDING 5
#define INTERACTION_ATLAS_BINDING 6
#include "interaction.glsl"

struct BiomeData {
    vec4 color;
    float precipitation;
    float temperature;
    uint groundLayer;
    float _padding;
    vec4 colorB;
    vec4 colorC;
};

// Global Biome SSBO shared across all planets in the frame
layout(std430, set = 0, binding = 2) readonly buffer GlobalBiomeBuffer {
    BiomeData globalBiomes[];
};

// Generated ground textures, one layer per GroundLayer (see GroundTextureGenerator.cs)
layout(set = 0, binding = 3) uniform sampler2DArray groundDetail;       // R colorB mask, G colorC mask, B grain*AO, A roughness
layout(set = 0, binding = 4) uniform sampler2DArray groundNormalHeight; // RGB tangent normal, A height
layout(set = 0, binding = 7) uniform sampler2D u_LocalSea;              // A = dynamic wet-sand hysteresis (LocalFluidPass)
layout(std140, set = 0, binding = 8) uniform LocalFluidParams {
    vec4 seaAnchorAndSize;
    vec4 windAnchorAndSize;
    vec4 tanU;
    vec4 tanV;
    vec4 upAndActive;
    vec4 baseWind;
    vec4 scrollAndSubstep;
    vec4 planetInfo;
} u_Fluid;

layout(location = 0) out vec4 outAlbedo;
layout(location = 1) out vec4 outNormal;
layout(location = 2) out vec4 outMaterial;

const float TILE_METERS = 4.0;           // matches GroundTextureGenerator.TileMeters
const uint SAND_LAYER   = 0u;
const uint ROCK_LAYER   = 1u;            // GroundLayer.Rock
const uint SOIL_LAYER   = 3u;            // GroundLayer.Soil
const uint GRASS_LAYER  = 4u;
const uint LITTER_LAYER = 5u;
const uint SNOW_LAYER   = 6u;            // GroundLayer.Snow

const vec3 ROCK_COLOR   = vec3(0.16, 0.15, 0.14);
const vec3 ROCK_COLOR_B = vec3(0.24, 0.21, 0.17);
const vec3 ROCK_COLOR_C = vec3(0.10, 0.13, 0.08);

const vec3 SNOW_COLOR   = vec3(0.92, 0.94, 0.97);
const vec3 SNOW_COLOR_B = vec3(0.80, 0.87, 0.96);
const vec3 SNOW_COLOR_C = vec3(0.62, 0.72, 0.84);

const vec3 BEACH_SAND_A = vec3(0.32, 0.27, 0.19); // warm quartz beach sand
const vec3 BEACH_SAND_B = vec3(0.42, 0.36, 0.26); // sun-bleached dry backshore sand
const vec3 BEACH_SAND_C = vec3(0.20, 0.16, 0.11); // damp coarse shore sand & shell grit

const float SHORE_M = 2.4;               // depth (m) below sea level over which steep/deep sea floor turns to rock
const float WET_BAND_M = 1.5;            // wet glossy swash band (m) above sea level on flat beaches
const float TERRAIN_MATERIAL_ID = 12.0 / 255.0; // SurfaceLighting.yml: Terrain

struct Ground {
    vec3 albedo;
    float roughness;
    float specular;
    float translucency;
    float height;
    vec3 normal; // unit normal in planet space
};

struct Projection {
    vec3 weights;
    vec3 signUp;
    vec3 p;    // position in tiles
    vec3 dpdx;
    vec3 dpdy;
    vec3 viewPlanet; // unit camera direction in planet space (for close-range height POM)
    float pomWeight; // 1 near camera, 0 beyond 26 m
    float camDist;   // distance to camera (m)
    float far; // 0 near, 1 where one tile is too small on screen to show
    float mid; // 0 near, 1 at mid/macro distance
};

// Fast 2D -> 2D hash for Heitz & Neyret hex/triangle stochastic tiling
vec2 hash22(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.xx + p3.yz) * p3.zy);
}

float hash31(vec3 p) {
    p = fract(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return fract((p.x + p.y) * p.z);
}

float valueNoise3(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float n000 = hash31(i + vec3(0,0,0)), n100 = hash31(i + vec3(1,0,0));
    float n010 = hash31(i + vec3(0,1,0)), n110 = hash31(i + vec3(1,1,0));
    float n001 = hash31(i + vec3(0,0,1)), n101 = hash31(i + vec3(1,0,1));
    float n011 = hash31(i + vec3(0,1,1)), n111 = hash31(i + vec3(1,1,1));
    return mix(
        mix(mix(n000, n100, f.x), mix(n010, n110, f.x), f.y),
        mix(mix(n001, n101, f.x), mix(n011, n111, f.x), f.y),
        f.z);
}

float fbm2(vec3 p) {
    return valueNoise3(p) * 0.6667 + valueNoise3(p * 2.07 + vec3(13.1, 7.7, 19.3)) * 0.3333;
}

float fbm3(vec3 p) {
    float s = 0.0, a = 0.5;
    for (int i = 0; i < 3; i++) {
        s += valueNoise3(p) * a;
        p = p * 2.07 + vec3(13.1, 7.7, 19.3);
        a *= 0.5;
    }
    return s;
}

// Eric Heitz & Fabrice Neyret 3-tap Hex/Triangle Stochastic Tiling with hex-coherent POM:
// anchors the hex lattice at un-displaced `uv` and marches POM directly on the dominant hex tile `uv + oDom`,
// eliminating mismatched-height flat streaks and distorted hex-cell crack seams!
void sampleHexPlane(uint layer, vec2 uv, vec2 dx, vec2 dy, vec3 viewTS, float pomDepth, out vec4 detail, out vec4 normalHeight) {
    // Skew UV into equilateral triangle lattice (~1.6 tiles per hex cell)
    const mat2 skew = mat2(1.0, 0.0, -0.57735027, 1.15470054);
    vec2 st = skew * (uv * 0.62);
    vec2 cell = floor(st);
    vec2 f = fract(st);

    vec2 v0, v1, v2;
    vec3 w;
    if (f.x + f.y <= 1.0) {
        v0 = cell;
        v1 = cell + vec2(1.0, 0.0);
        v2 = cell + vec2(0.0, 1.0);
        w = vec3(1.0 - f.x - f.y, f.x, f.y);
    } else {
        v0 = cell + vec2(1.0, 1.0);
        v1 = cell + vec2(0.0, 1.0);
        v2 = cell + vec2(1.0, 0.0);
        w = vec3(f.x + f.y - 1.0, 1.0 - f.x, 1.0 - f.y);
    }

    vec2 o0 = hash22(v0);
    vec2 o1 = hash22(v1);
    vec2 o2 = hash22(v2);

    float fl = float(layer);
    vec2 pomDelta = vec2(0.0);
    if (pomDepth > 0.0005) {
        // March POM against the dominant visible hex tile so parallax displacement matches the rendered heightfield!
        vec2 oDom = (w.x >= w.y && w.x >= w.z) ? o0 : (w.y >= w.z ? o1 : o2);
        vec2 domUV = uv + oDom;
        float hitD;
        vec2 marched = pomRaymarchArray(groundNormalHeight, fl, domUV, dx, dy, normalize(viewTS), pomDepth, 6, hitD);
        pomDelta = marched - domUV;
    }

    vec2 baseUV = uv + pomDelta;
    vec4 nh0 = textureGrad(groundNormalHeight, vec3(baseUV + o0, fl), dx, dy);
    vec4 nh1 = textureGrad(groundNormalHeight, vec3(baseUV + o1, fl), dx, dy);
    vec4 nh2 = textureGrad(groundNormalHeight, vec3(baseUV + o2, fl), dx, dy);

    // Smooth height-biased barycentric blend: preserves crisp micro-detail without harsh hex-polygon seams
    vec3 h = vec3(nh0.a, nh1.a, nh2.a);
    vec3 bw = max(w * w * (0.40 + h * 0.75), vec3(1e-4));
    float maxW = max(bw.x, max(bw.y, bw.z)) - 0.28;
    bw = max(bw - maxW, vec3(0.0));
    bw /= (bw.x + bw.y + bw.z);

    vec4 d0 = textureGrad(groundDetail, vec3(baseUV + o0, fl), dx, dy);
    vec4 d1 = textureGrad(groundDetail, vec3(baseUV + o1, fl), dx, dy);
    vec4 d2 = textureGrad(groundDetail, vec3(baseUV + o2, fl), dx, dy);

    normalHeight = nh0 * bw.x + nh1 * bw.y + nh2 * bw.z;
    detail       = d0  * bw.x + d1  * bw.y + d2  * bw.z;
}

// Whiteout triplanar normal blend: transforms each axis's tangent normal cleanly into planet space
// (respecting axis sign so negative cube faces never invert lighting) without flattening detail.
vec3 whiteoutTriplanar(vec3 geomN, vec3 tX, vec3 tY, vec3 tZ, vec3 w) {
    vec3 nX = vec3(0.0, tX.y, tX.x * (geomN.x >= 0.0 ? 1.0 : -1.0));
    vec3 nY = vec3(tY.x, 0.0, tY.y * (geomN.y >= 0.0 ? 1.0 : -1.0));
    vec3 nZ = vec3(tZ.x * (geomN.z >= 0.0 ? 1.0 : -1.0), tZ.y, 0.0);

    // Whiteout blend onto geomN per contributing plane
    vec3 blendedX = normalize(vec3(geomN.x, geomN.y + nX.y, geomN.z + nX.z));
    vec3 blendedY = normalize(vec3(geomN.x + nY.x, geomN.y, geomN.z + nY.z));
    vec3 blendedZ = normalize(vec3(geomN.x + nZ.x, geomN.y + nZ.y, geomN.z));
    return normalize(blendedX * w.x + blendedY * w.y + blendedZ * w.z);
}

// Triplanar sample of one ground layer with 3-scale macro breakup (4m micro -> 28m mid -> 250m+ orbital).
// Only runs POM on the primary surface's single dominant triplanar plane and skips 3-tap hex on weak/underwater planes!
Ground sampleGround(uint layer, vec3 colorA, vec3 colorB, vec3 colorC, Projection proj, vec3 geomN, float macroMid, float macroFar, bool allowPom, bool simpleHex) {
    vec4 detail = vec4(0.0);
    float height = 0.0;
    vec3 tX = vec3(0.0, 0.0, 1.0), tY = vec3(0.0, 0.0, 1.0), tZ = vec3(0.0, 0.0, 1.0);
    vec4 d, nh;

    // On GRASS_LAYER: up close (< 165 m) where 3-ring GPU Bezier grass blades grow, show rich earthy soil/loam +
    // mossy root-mat, then smoothly transition into color-matched meadow turf where Far 3D blades taper out (155..195 m)!
    uint sampleLayer = layer;
    float nearSoilMask = 0.0;
    if (layer == GRASS_LAYER) {
        nearSoilMask = 1.0 - smoothstep(65.0, 165.0, proj.camDist);
        if (nearSoilMask > 0.5) sampleLayer = SOIL_LAYER;
    }

    if (proj.far < 0.99) {
        // Close-range heightfield POM depth per ground layer (only on dominant triplanar axis of primary layer!)
        float layerPom = (sampleLayer == ROCK_LAYER) ? 0.024 : (sampleLayer == SOIL_LAYER || sampleLayer == LITTER_LAYER ? 0.020 : 0.016);
        float effPom = allowPom ? (layerPom * proj.pomWeight) : 0.0;
        float fl = float(sampleLayer);
        bool domX = proj.weights.x >= proj.weights.y && proj.weights.x >= proj.weights.z;
        bool domY = !domX && proj.weights.y >= proj.weights.z;
        bool domZ = !domX && !domY;

        if (proj.weights.x > 0.0) {
            if (simpleHex || proj.weights.x < 0.14) {
                nh = textureGrad(groundNormalHeight, vec3(proj.p.zy, fl), proj.dpdx.zy, proj.dpdy.zy);
                d  = textureGrad(groundDetail,       vec3(proj.p.zy, fl), proj.dpdx.zy, proj.dpdy.zy);
            } else {
                vec3 vTS = vec3(proj.viewPlanet.z, proj.viewPlanet.y, abs(proj.viewPlanet.x));
                float planePom = domX ? effPom * smoothstep(0.25, 0.55, proj.weights.x) : 0.0;
                sampleHexPlane(sampleLayer, proj.p.zy, proj.dpdx.zy, proj.dpdy.zy, vTS, planePom, d, nh);
            }
            detail += d * proj.weights.x;
            height += nh.a * proj.weights.x;
            tX = nh.xyz * 2.0 - 1.0;
        }
        if (proj.weights.y > 0.0) {
            if (simpleHex || proj.weights.y < 0.14) {
                nh = textureGrad(groundNormalHeight, vec3(proj.p.xz, fl), proj.dpdx.xz, proj.dpdy.xz);
                d  = textureGrad(groundDetail,       vec3(proj.p.xz, fl), proj.dpdx.xz, proj.dpdy.xz);
            } else {
                vec3 vTS = vec3(proj.viewPlanet.x, proj.viewPlanet.z, abs(proj.viewPlanet.y));
                float planePom = domY ? effPom * smoothstep(0.25, 0.55, proj.weights.y) : 0.0;
                sampleHexPlane(sampleLayer, proj.p.xz, proj.dpdx.xz, proj.dpdy.xz, vTS, planePom, d, nh);
            }
            detail += d * proj.weights.y;
            height += nh.a * proj.weights.y;
            tY = nh.xyz * 2.0 - 1.0;
        }
        if (proj.weights.z > 0.0) {
            if (simpleHex || proj.weights.z < 0.14) {
                nh = textureGrad(groundNormalHeight, vec3(proj.p.xy, fl), proj.dpdx.xy, proj.dpdy.xy);
                d  = textureGrad(groundDetail,       vec3(proj.p.xy, fl), proj.dpdx.xy, proj.dpdy.xy);
            } else {
                vec3 vTS = vec3(proj.viewPlanet.x, proj.viewPlanet.y, abs(proj.viewPlanet.z));
                float planePom = domZ ? effPom * smoothstep(0.25, 0.55, proj.weights.z) : 0.0;
                sampleHexPlane(sampleLayer, proj.p.xy, proj.dpdx.xy, proj.dpdy.xy, vTS, planePom, d, nh);
            }
            detail += d * proj.weights.z;
            height += nh.a * proj.weights.z;
            tZ = nh.xyz * 2.0 - 1.0;
        }
    }

    // Mid-scale (28 m) tile breakup so medium hillsides never look flat or repetitive
    vec2 midUv = proj.weights.y >= max(proj.weights.x, proj.weights.z) ? proj.p.xz
               : (proj.weights.x >= proj.weights.z ? proj.p.zy : proj.p.xy);
    vec4 midDetail = texture(groundDetail, vec3(midUv * (1.0 / 7.0), float(sampleLayer)));
    vec4 avgDetail = textureLod(groundDetail, vec3(0.5, 0.5, float(sampleLayer)), 16.0);

    // At orbital distance, keep rich macro color breakup instead of washing out to one solid flat color
    vec4 farDetail = vec4(
        clamp(avgDetail.r + (macroFar - 0.5) * 0.55, 0.0, 1.0),
        clamp(avgDetail.g + (macroMid - 0.5) * 0.45, 0.0, 1.0),
        clamp(0.46 + (macroFar - 0.5) * 0.24 + (macroMid - 0.5) * 0.14, 0.22, 0.78),
        avgDetail.a
    );
    detail = mix(detail, farDetail, proj.far);

    // Combine micro tint + 28m macro tonal variation + 250m geological variation
    vec3 effColorA = colorA;
    vec3 effColorB = colorB;
    vec3 effColorC = colorC;
    if (nearSoilMask > 0.01) {
        // Under 3D grass blades: rich dark earthy soil (colorC) + mossy root-mat (darkened colorA)
        vec3 soilBase = colorC * 0.92;
        vec3 mossMat  = mix(colorC * 0.78, colorA * 0.68, 0.55);
        vec3 pebble   = colorC * 1.18 + vec3(0.025, 0.022, 0.018);
        effColorA = mix(colorA, soilBase, nearSoilMask);
        effColorB = mix(colorB, mossMat,  nearSoilMask);
        effColorC = mix(colorC, pebble,   nearSoilMask);
    }

    vec3 albedo = mix(mix(effColorA, effColorB, detail.r), effColorC, detail.g);
    float microGrain = 0.52 + detail.b * 0.96;                        // centered around 1.0, carries baked cavity AO
    float midBreakup = 0.78 + midDetail.b * 0.44;                     // 28 m natural brightness patches
    float macroBreakup = 0.76 + macroMid * 0.30 + (macroFar - 0.5) * 0.32;
    albedo *= mix(microGrain * midBreakup, macroBreakup, proj.far * 0.85);
    albedo *= mix(1.0, macroBreakup, 0.45);

    // Tier-3 orbital forest canopy coloration for LeafLitter biomes so forests read richly from space & air
    if (layer == LITTER_LAYER && proj.far > 0.05) {
        float canopyPatch = smoothstep(0.28, 0.74, macroMid * 0.62 + macroFar * 0.38);
        vec3 canopyTint = mix(colorA * 0.58, colorC * 0.72, macroMid);
        albedo = mix(albedo, canopyTint, proj.far * canopyPatch * 0.52);
    }

    // Physical roughness directly from the authored texture A channel; only Snow gets ice-blue Terrain scatter!
    float roughness = clamp(mix(detail.a, avgDetail.a + (macroMid - 0.5) * 0.14, proj.far), 0.10, 0.98);
    if (nearSoilMask > 0.01) roughness = mix(roughness, 0.90, nearSoilMask * 0.65);
    float specular = (layer == SNOW_LAYER) ? 0.52 : (layer == ROCK_LAYER ? 0.40 : 0.24);
    float translucency = (layer == SNOW_LAYER) ? 0.45 : 0.0;

    vec3 blendedN = whiteoutTriplanar(geomN, tX, tY, tZ, proj.weights);
    Ground g;
    g.albedo = clamp(albedo, 0.0, 1.0);
    g.roughness = roughness;
    g.specular = specular;
    g.translucency = translucency;
    g.height = mix(height, macroMid, proj.far);
    g.normal = normalize(mix(blendedN, geomN, proj.far));
    return g;
}

// Height-based material blend: lets whichever surface stands higher poke through crevices first.
Ground heightBlend(Ground a, Ground b, float t) {
    float ha = a.height + (1.0 - t);
    float hb = b.height + t;
    float top = max(ha, hb) - 0.18;
    float wa = max(ha - top, 0.0);
    float wb = max(hb - top, 0.0);
    float k = wb / max(wa + wb, 1e-5);

    Ground g;
    g.albedo       = mix(a.albedo, b.albedo, k);
    g.roughness    = mix(a.roughness, b.roughness, k);
    g.specular     = mix(a.specular, b.specular, k);
    g.translucency = mix(a.translucency, b.translucency, k);
    g.height       = mix(a.height, b.height, k);
    g.normal       = normalize(mix(a.normal, b.normal, k));
    return g;
}

void main() {
    float height = fragClimate.x;
    float precipitation = fragClimate.y;
    float temperature = fragClimate.z;

    vec3 geomN = normalize(fragNormal);
    vec3 planetUp = normalize(fragUp);
    vec3 sphereDir = normalize(fragPlanetPos);
    vec3 posDx = dFdx(fragTexturePos);
    vec3 posDy = dFdy(fragTexturePos);

    float seaLevel = fragSeaLevel;
    float camDist = length(fragRelPos);
    if (height < seaLevel && fragSeaDrawn == 0.0) {
        // Rich orbital ocean bathymetry: turquoise continental shelves transitioning into deep abyssal sapphire blue!
        float shelf = clamp((height - (seaLevel - 0.14)) / 0.14, 0.0, 1.0);
        float bathyVar = fbm2(sphereDir * 24.0);
        vec3 deepSea  = vec3(0.015, 0.055, 0.175);
        vec3 midSea   = vec3(0.032, 0.145, 0.320);
        vec3 shelfSea = vec3(0.085, 0.385, 0.465);
        vec3 waterColor = mix(deepSea, midSea, smoothstep(0.0, 0.68, clamp(height / max(seaLevel, 1e-5), 0.0, 1.0)));
        waterColor = mix(waterColor, shelfSea, shelf * shelf * (0.65 + 0.35 * bathyVar));
        outAlbedo = vec4(waterColor, 1.0);
        outNormal = vec4(Turn(fragTurn, sphereDir) * 0.5 + 0.5, 0.0);
        outMaterial = vec4(0.14, 0.55, 14.0 / 255.0, 0.0); // Water LUT row
        return;
    }

    // Low-frequency 45 m & 285 m macro breakup evaluated per-vertex in terrain.vert (saves 32 3D hashes/px!)
    bool underwater = height < seaLevel;
    float orbBlend = smoothstep(350.0, 2400.0, camDist);
    float macroMid = fragMacro.x;
    float macroFar = fragMacro.y;

    // Subtle aerial/orbital mountain-ridge macro normal relief so continents & ranges catch crisp raking sunlight from the air!
    if (orbBlend > 0.05 && !underwater) {
        vec3 refAx = abs(sphereDir.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
        vec3 tU = normalize(cross(refAx, sphereDir));
        vec3 tV = cross(sphereDir, tU);
        const float eps = 0.0022;
        float hC = fbm2(sphereDir * 95.0);
        float hU = fbm2(normalize(sphereDir + tU * eps) * 95.0);
        float hV = fbm2(normalize(sphereDir + tV * eps) * 95.0);
        float reliefAmp = orbBlend * (0.14 + 0.32 * smoothstep(0.04, 0.28, 1.0 - clamp(dot(geomN, planetUp), 0.0, 1.0)));
        geomN = normalize(geomN - (tU * (hU - hC) + tV * (hV - hC)) * (reliefAmp / eps * 0.0045));
    }

    // Coastal geomorphology masks in exact physical meters (scale-invariant from 100 m to 8,848 m planets!)
    float reliefM = max(fragRelief, 1.0);
    float aboveSeaM = (height - seaLevel) * reliefM;
    float slope = 1.0 - clamp(dot(geomN, planetUp), 0.0, 1.0);
    // Near sea level (within ~6..18 m), steeper headlands expose stratified sea-cliff bedrock earlier than inland hills;
    // inland hillside embankments keep earthy loam/grass until genuinely steep cliff slopes (> 0.16..0.38).
    float coastProx = 1.0 - smoothstep(6.0, 18.0, abs(aboveSeaM));
    float rockFromSlope = smoothstep(mix(0.16, 0.055, coastProx), mix(0.38, 0.165, coastProx), slope);

    // Depositional sandy beach & sunlit shallow sandy seabed on gentle, non-polar shores:
    // stretches from ~5.5 m underwater (creates natural emerald-turquoise bays!) up to ~2.5-3.8 m dry berm
    float beachTopM = 3.2 + (macroMid - 0.5) * 1.6 + (macroFar - 0.5) * 1.0;
    float beachBotM = -5.5 + (macroMid - 0.5) * 1.8;
    float beachAlt = smoothstep(beachBotM - 2.2, beachBotM + 1.2, aboveSeaM) * (1.0 - smoothstep(beachTopM - 1.2, beachTopM + 1.0, aboveSeaM));
    float beachGentle = 1.0 - smoothstep(0.032, 0.088, slope);
    float beachWarm = smoothstep(0.16, 0.30, temperature);
    float beachMask = beachAlt * beachGentle * beachWarm;

    // Deep seabed & rocky headlands turn to bare rock; shallow sandy bays stay bright sunlit sand!
    float seabedRock = smoothstep(0.0, SHORE_M, -aboveSeaM) * (1.0 - beachMask);
    float steep = max(rockFromSlope, seabedRock);

    Projection proj;
    proj.p = fragTexturePos / TILE_METERS;
    proj.dpdx = posDx / TILE_METERS;
    proj.dpdy = posDy / TILE_METERS;
    float gradLen = max(length(proj.dpdx), length(proj.dpdy));
    proj.far = smoothstep(0.18, 0.72, gradLen);
    proj.mid = smoothstep(0.03, 0.25, gradLen);
    proj.signUp = sign(geomN);
    proj.camDist = camDist;
    proj.viewPlanet = camDist > 1e-4 ? normalize(TurnInv(fragTurn, -fragRelPos)) : planetUp;
    // Disable micro-POM underwater (invisible through wavy refracting sea); crisp out to 50 m (sub-pixel beyond 50 m)
    proj.pomWeight = underwater ? 0.0 : (1.0 - smoothstep(24.0, 50.0, camDist));

    // Fast 6th-power triplanar weights (3 multiplies instead of 3 transcendental pow() calls!)
    vec3 absN = abs(geomN);
    vec3 a2 = absN * absN;
    vec3 weights = a2 * a2 * a2;
    weights /= max(weights.x + weights.y + weights.z, 1e-5);
    weights = max(weights - 0.02, 0.0);
    proj.weights = weights / max(weights.x + weights.y + weights.z, 1e-5);

    // 3-tap hex stochastic tiling matters up close; past 18 m (10 m secondary), mip filtering + 28 m midDetail +
    // per-vertex macro breakup eliminate tiling at 1/3 the texture bandwidth!
    bool primarySimple = underwater || camDist > 18.0;
    bool secondarySimple = underwater || camDist > 10.0;

    uint primaryLayer = ROCK_LAYER;
    Ground ground;
    if (steep >= 0.999) {
        // Pure deep seabed or sheer coastal cliff: skip biome search & biomeA/biomeB sampling entirely!
        float strataBand = 0.88 + 0.20 * sin(height * reliefM * 2.2 + macroMid * 4.5);
        ground = sampleGround(ROCK_LAYER, ROCK_COLOR * strataBand, ROCK_COLOR_B * strataBand, ROCK_COLOR_C, proj, geomN, macroMid, macroFar, !underwater, primarySimple);
    } else if (beachMask >= 0.99 && steep <= 0.01) {
        // Pure sandy beach or sunlit shallow sandy bay: skip biome search (fast single-layer sand!)
        primaryLayer = SAND_LAYER;
        ground = sampleGround(SAND_LAYER, BEACH_SAND_A, BEACH_SAND_B, BEACH_SAND_C, proj, geomN, macroMid, macroFar, !underwater, primarySimple);
    } else {
        // Noise-warped climate lookup breaks straight geometric biome lines into natural interlocking transitions
        vec2 climateWarp = vec2(macroMid - 0.5, macroFar - 0.5) * 0.045;
        vec2 climateCoords = clamp(vec2(precipitation, temperature) + climateWarp, 0.0, 1.0);

        uint nearest = 0u, second = 0u;
        float nearestDistance = 1e10, secondDistance = 1e10;

        uint count = min(fragBiomeCount, 50u);
        for (uint i = 0u; i < count; i++) {
            BiomeData biome = globalBiomes[fragBiomeOffset + i];
            float normalizedTemp = clamp((biome.temperature + 150.0) / 300.0, 0.0, 1.0);
            vec2 biomeClimate = vec2(biome.precipitation, normalizedTemp);

            float dist = distance(climateCoords, biomeClimate);
            if (dist < nearestDistance) {
                second = nearest;
                secondDistance = nearestDistance;
                nearest = i;
                nearestDistance = dist;
            } else if (dist < secondDistance) {
                second = i;
                secondDistance = dist;
            }
        }

        BiomeData a = globalBiomes[fragBiomeOffset + nearest];
        primaryLayer = beachMask > 0.5 ? SAND_LAYER : a.groundLayer;
        ground = sampleGround(a.groundLayer, a.color.rgb, a.colorB.rgb, a.colorC.rgb, proj, geomN, macroMid, macroFar, true, primarySimple);

        // Wider organic height-blended biome border (0.085 climate span)
        float border = clamp(0.5 - (secondDistance - nearestDistance) / 0.085, 0.0, 1.0);
        if (count > 1u && border > 0.01) {
            BiomeData b = globalBiomes[fragBiomeOffset + second];
            ground = heightBlend(ground, sampleGround(b.groundLayer, b.color.rgb, b.colorB.rgb, b.colorC.rgb, proj, geomN, macroMid, macroFar, false, secondarySimple), border);
        }

        if (beachMask > 0.01) {
            Ground sand = sampleGround(SAND_LAYER, BEACH_SAND_A, BEACH_SAND_B, BEACH_SAND_C, proj, geomN, macroMid, macroFar, false, secondarySimple);
            ground = heightBlend(ground, sand, beachMask);
        }

        if (steep > 0.01) {
            float strataBand = 0.88 + 0.20 * sin(height * reliefM * 2.2 + macroMid * 4.5);
            Ground rock = sampleGround(ROCK_LAYER, ROCK_COLOR * strataBand, ROCK_COLOR_B * strataBand, ROCK_COLOR_C, proj, geomN, macroMid, macroFar, false, secondarySimple);
            ground = heightBlend(ground, rock, steep);
        }

        // Alpine altitude snowline on high cold peaks (collects on flatter ledges, slides off sheer vertical cliffs)
        float snowAlt = smoothstep(0.68, 0.86, height + (0.45 - temperature) * 0.35 + (macroFar - 0.5) * 0.08);
        float snowSlope = 1.0 - smoothstep(0.24, 0.48, slope);
        float snowMask = snowAlt * snowSlope;
        if (snowMask > 0.01 && a.groundLayer != SNOW_LAYER) {
            Ground snow = sampleGround(SNOW_LAYER, SNOW_COLOR, SNOW_COLOR_B, SNOW_COLOR_C, proj, geomN, macroMid, macroFar, false, secondarySimple);
            ground = heightBlend(ground, snow, snowMask);
        }
    }

    // Slope-aware coastal wetness + dynamic local wave/wake wet-sand hysteresis (LocalFluidPass):
    //  - Gentle beaches: dark mirror-glossy wet swash sand (reflects sky & headlands!) + receding slow-drying trails
    //  - Steep cliffs: tall wet spray/splash zone (~3.6 m) + dark olive intertidal kelp/algae waterline band
    float wetTopM = mix(WET_BAND_M, 3.6, rockFromSlope) + (macroMid - 0.5) * mix(0.5, 1.0, rockFromSlope);
    float wet = (1.0 - smoothstep(-0.3, wetTopM, aboveSeaM)) * smoothstep(-SHORE_M * 0.6, -0.1, aboveSeaM);
    if (camDist < 42.0 && min(u_Fluid.upAndActive.w, u_Fluid.seaAnchorAndSize.w - 0.5) > 0.5 && aboveSeaM > -1.5 && aboveSeaM < 4.5) {
        vec3 relF = fragPlanetPos - u_Fluid.seaAnchorAndSize.xyz;
        vec2 fUv = vec2(dot(relF, u_Fluid.tanU.xyz), dot(relF, u_Fluid.tanV.xyz)) / u_Fluid.seaAnchorAndSize.w + 0.5;
        if (fUv.x > 0.01 && fUv.x < 0.99 && fUv.y > 0.01 && fUv.y < 0.99) {
            float edge = min(min(fUv.x, 1.0 - fUv.x), min(fUv.y, 1.0 - fUv.y));
            float dynWet = textureLod(u_LocalSea, fUv, 0.0).a * smoothstep(0.01, 0.14, edge);
            wet = max(wet, dynWet * 0.94);
        }
    }
    if (wet > 0.001) {
        // Intertidal marine algae/barnacle band on rocky cliffs right at the waterline
        float algaeBand = rockFromSlope * smoothstep(-1.2, -0.2, aboveSeaM) * (1.0 - smoothstep(0.3, 1.2, aboveSeaM)) * (0.45 + 0.55 * macroMid);
        ground.albedo = mix(ground.albedo, vec3(0.09, 0.11, 0.05), algaeBand * 0.72);
        // Wet porous sand gets a mirror-like thin water film (roughness ~0.06); wet cliff rock stays slightly rougher (~0.17)
        float wetRough = mix(0.06, 0.17, rockFromSlope);
        float wetSpec  = mix(0.86, 0.72, rockFromSlope);
        float wetDark  = mix(0.44, 0.42, rockFromSlope);
        ground.albedo *= mix(1.0, wetDark, wet);
        ground.roughness = mix(ground.roughness, wetRough, wet);
        ground.specular = mix(ground.specular, wetSpec, wet);
    }
    // Subtle organic high-tide wrack/damp-transition edge on sandy beaches
    if (beachMask > 0.25 && aboveSeaM > 1.0 && aboveSeaM < 2.8) {
        float wrack = exp(-pow((aboveSeaM - (wetTopM + 0.3)) / 0.35, 2.0)) * beachMask * (0.4 + 0.6 * macroMid);
        ground.albedo *= mix(1.0, 0.78, wrack * 0.45);
    }

    // Unpack interaction tile count (low 28 bits) and F9 ground debug visualization mode (top 4 bits)
    uint interactTiles = fragInteractInfo.x & 0x0FFFFFFFu;
    uint debugMode     = (fragInteractInfo.x >> 28u) & 0xFu;

    // Persistent 3D footprints, body crawl trails, and tire ruts from the CubeSphere Spatial-Hash SurfaceInteractionField!
    if (camDist < 48.0 && interactTiles > 0u && steep < 0.75) {
        float dep;
        vec2 gUV;
        uint fSide;
        vec3 pDir = normalize(fragPlanetPos);
        if (sampleInteractionFootprint(pDir, interactTiles, fragInteractInfo.y, dep, gUV, fSide)) {
            float fade = (1.0 - smoothstep(30.0, 48.0, camDist)) * (1.0 - steep);
            vec3 axX, axY;
            interactionCubeTangents(fSide, axX, axY);
            vec3 tU = normalize(axX - pDir * dot(axX, pDir));
            vec3 tV = normalize(axY - pDir * dot(axY, pDir));
            // Signed surface normal perturbation: sculpts BOTH recessed bowls (dep > 0) AND velocity-pushed raised lips (dep < 0)!
            float dentStrength = (primaryLayer == SAND_LAYER || primaryLayer == SNOW_LAYER) ? 0.65 : 0.38;
            ground.normal = normalize(ground.normal + (tU * gUV.x + tV * gUV.y) * (dentStrength * fade));
            // Compacted interior (dep > 0) is subtly shadowed & smoother; displaced raised lip (dep < 0) is looser & slightly brighter
            float pit = clamp(dep * fade, 0.0, 1.0);
            float lip = clamp(-dep * fade, 0.0, 1.0);
            ground.albedo *= mix(vec3(1.0), vec3(0.76, 0.72, 0.65), pit);
            ground.albedo *= mix(vec3(1.0), vec3(1.09, 1.07, 1.03), lip);
            ground.roughness = mix(ground.roughness, max(0.36, ground.roughness - 0.14), pit);
            ground.roughness = mix(ground.roughness, min(0.98, ground.roughness + 0.08), lip);
        }
    }

    // F9 On-Ground 2D Debug Visualizer:
    //   Mode 1 = Live CubeSphere SurfaceInteractionField (Cyan/White = permanent B>0 footprints/ruts,
    //            Gold/Amber = permanent B<0 velocity-raised lips, Red/Green = live RG push vector, Magenta = A crush, Grid = 4m tiles)
    //   Mode 2 = Terrain POM Displacement Heightmap (deep purple cavities -> teal mid -> gold/white peaks)
    if (debugMode == 1u && interactTiles > 0u) {
        vec4 dbgField;
        vec2 dbgUv;
        bool hasTile;
        sampleInteractionDebug(normalize(fragPlanetPos), interactTiles, fragInteractInfo.y, dbgField, dbgUv, hasTile);
        vec3 vis = ground.albedo * 0.38;
        if (hasTile) {
            float edge = max(step(dbgUv.x, 0.015), max(step(0.985, dbgUv.x), max(step(dbgUv.y, 0.015), step(0.985, dbgUv.y))));
            float subGrid = max(step(fract(dbgUv.x * 8.0), 0.03), step(fract(dbgUv.y * 8.0), 0.03));
            vis += vec3(0.01, 0.04, 0.02) + vec3(0.02, 0.12, 0.05) * subGrid + vec3(0.10, 0.75, 0.25) * edge;

            // RG horizontal push vector around each skeleton limb
            float pushMag = clamp(length(dbgField.rg), 0.0, 1.0);
            vec3 pushCol = vec3(0.5 + 0.5 * dbgField.r, 0.5 + 0.5 * dbgField.g, 0.05);
            vis = mix(vis, pushCol * 0.90, clamp(pushMag * 0.85, 0.0, 0.85));

            // A elastic grass crush halo (magenta)
            vis = mix(vis, vec3(0.85, 0.12, 0.75), clamp(dbgField.a * 0.55, 0.0, 0.55));

            // B < 0 permanent velocity-pushed raised displacement lip (warm gold/amber)
            float lip = clamp(-dbgField.b * 1.8, 0.0, 1.0);
            vis = mix(vis, vec3(1.0, 0.72, 0.12), smoothstep(0.04, 0.45, lip));

            // B > 0 permanent ground depression (bright electric cyan -> white core for crisp left/right feet & body!)
            float foot = clamp(dbgField.b, 0.0, 1.0);
            vis = mix(vis, mix(vec3(0.05, 0.75, 1.0), vec3(1.0, 1.0, 1.0), foot), smoothstep(0.02, 0.35, foot));
        }
        ground.albedo = clamp(vis, 0.0, 1.0);
    } else if (debugMode == 2u) {
        float h = clamp(ground.height, 0.0, 1.0);
        vec3 hCol = mix(vec3(0.06, 0.03, 0.14), vec3(0.05, 0.45, 0.55), smoothstep(0.0, 0.5, h));
        hCol = mix(hCol, vec3(0.95, 0.88, 0.45), smoothstep(0.5, 1.0, h));
        ground.albedo = hCol;
    }

    outAlbedo = vec4(ground.albedo, 1.0);
    outNormal = vec4(Turn(fragTurn, ground.normal) * 0.5 + 0.5, 0.15); // subtle view-dependent roughness
    outMaterial = vec4(ground.roughness, ground.specular, TERRAIN_MATERIAL_ID, ground.translucency);
}
