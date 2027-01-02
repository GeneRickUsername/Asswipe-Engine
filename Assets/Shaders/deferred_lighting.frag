#version 460

// Enable Ray Query extension for inline hardware raytracing
#extension GL_EXT_ray_query : require
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference_uvec2 : require

// =============================================================================
// SET 0: G-BUFFER SAMPLERS & SHADING DATA
// =============================================================================
// MGSV / Fox Engine g-buffer (see Assets/Prototypes/Materials/SurfaceLighting.yml):
layout(set = 0, binding = 0) uniform sampler2D u_RT0;      // RGB albedo, A how much it glows (glow.glsl)
layout(set = 0, binding = 1) uniform sampler2D u_RT1;      // RGB world normal, A view-dependent roughness coefficient
layout(set = 0, binding = 2) uniform sampler2D u_RT2;      // R roughness, G specular, B material ID, A SSS translucency
layout(set = 0, binding = 3) uniform sampler2D u_DepthMap; // 32-bit float, reversed Z (1 = near, 0 = far / sky)

#define PROBE_LIGHT 4
#define PROBE_TABLE 9
#define PROBE_PLACES 10
#define PROBE_TRUST 14
#include "probes.glsl"
#include "sea_light.glsl"

struct DirectLight {
    vec4 position;      // xyz: position, w: type (0=Dir, 1=Point, 2=Spot)
    vec4 direction;     // xyz: forward direction, w: range
    vec4 color;         // rgb: color, a: intensity
    mat4 lightViewProj; // Kept for layout compatibility (unused by RT)
    vec4 params;        // x: innerCone, y: outerCone, z: shadowBias, w: unused
};

layout(std430, set = 0, binding = 5) readonly buffer LightBuffer {
    DirectLight lights[];
} u_LightBuffer;

// Material-ID lighting LUT (SurfaceLightingLut): what the g-buffer leaves out, looked up by RT2.B.
struct SurfaceLighting {
    vec4 specular; // rgb: specular tint of non-metals (F0 = 0.08 * specular * tint), a: metalness (F0 from the albedo)
    vec4 scatter;  // rgb: colour of light scattered under the surface, a: wrap round the terminator at translucency 1
    vec4 params;   // x: fresnel strength, y: diffuse kept on a fully metallic pixel
};
layout(std140, set = 0, binding = 7) uniform SurfaceLightingLut {
    SurfaceLighting surfaces[16];
} u_Lut;

layout(set = 0, binding = 6) uniform LightCounts {
    uint activeProbeCount;
    uint activeLightCount;
} u_Counts;

// Clustered light culling (LightClusterGrid.cs; keep the constants in step). One region per frame in flight, at
// pc.cameraForward.w. Header: [0] directional count, [1..14) camera basis + projection the lights were binned with,
// [16..32) directional light indices, then (offset, count) per cluster, then the index list.
const uint CLUSTER_TILES_X = 16u, CLUSTER_TILES_Y = 9u, CLUSTER_SLICES = 24u;
const uint CLUSTER_DIR_BASE = 16u, CLUSTER_MAX_DIR = 16u;
const uint CLUSTER_BASE = CLUSTER_DIR_BASE + CLUSTER_MAX_DIR;
const uint CLUSTER_INDEX_BASE = CLUSTER_BASE + CLUSTER_TILES_X * CLUSTER_TILES_Y * CLUSTER_SLICES * 2u;
layout(std430, set = 0, binding = 8) readonly buffer LightClusters { uint u_Clusters[]; };

#define SKY_PARAMS 11
#define SKY_TRANSMITTANCE 12
#define SKY_VIEW 13
#define PLANET_SPOM_ALBEDO 17
#define PLANET_SPOM_HEIGHT 18
layout(set = 0, binding = 19) uniform sampler2D u_SunShadow; // half-res (0.5x) RT sun shadow mask (RGB shadow, A valid)
#include "sky.glsl"
#include "glow.glsl"
#define MOUTHS 16
#include "mouths.glsl"

// =============================================================================
// SET 1: RAY TRACING ACCELERATION STRUCTURE
// =============================================================================
// Replaces u_SpotShadowMapArray and u_PointShadowMapArray
layout(set = 1, binding = 0) uniform accelerationStructureEXT u_TopLevelAS;

// =============================================================================
// PUSH CONSTANTS & OUTPUTS
// =============================================================================
layout(push_constant) uniform PushConstants {
    mat4 invViewProj;     // to places measured from the camera
    vec4 cameraPos;       // w = lamps that throw shadows at one place, the strongest ones (1024: all of them)
    vec4 cameraForward;   // xyz forward, w = this frame's first uint in u_Clusters
    vec4 clusterParams;   // x slice scale, y near, z = 1 when there is bounced light, w = 0 when the TLAS may not be traced, else 1 + how many pieces of glass light gets through
    vec4 ambientFallback; // rgb ambient where no bounced light is known, w = exposure (linear scale, applied here: pre-exposed HDR)
} pc;

layout(location = 0) out vec4 out_Color;

const uint WATER = 14u; // SurfaceLighting.yml: the surface of the sea, whose troughs are not under water

#define HIT_THINGS 15
#include "hit.glsl"
#define GLASS_SCENE u_TopLevelAS
#define GLASS_PASSES (int(pc.clusterParams.w + 0.5) - 1)
#include "glass.glsl"

// Reconstruct World Position from native hardware depth buffer
// Distance falloff, windowed to reach 0 at the light's range, so culling a light past its range leaves no hard edge.
float RangeFalloff(float dist, float range) {
    float x = dist / max(range, 1e-4);
    float window = clamp(1.0 - x * x * x * x, 0.0, 1.0);
    return window * window / (1.0 + 0.09 * dist + 0.032 * dist * dist);
}

// From the camera: it stays exact however far the camera is from the world's origin.
vec3 FromCamera(vec2 uv, float depth) {
    vec4 at = pc.invViewProj * vec4(uv * 2.0 - 1.0, depth, 1.0);
    return at.xyz / at.w;
}

// =============================================================================
// CLUSTER LOOKUP
// =============================================================================
float ClusterFloat(uint base, uint i) { return uintBitsToFloat(u_Clusters[base + i]); }

// The cluster of a world position, projected with the same camera basis the CPU binned with.
uint FindCluster(uint base, vec3 worldPos) {
    vec3 rel = worldPos - pc.cameraPos.xyz;
    vec3 right = vec3(ClusterFloat(base, 1u), ClusterFloat(base, 2u), ClusterFloat(base, 3u));
    vec3 up    = vec3(ClusterFloat(base, 4u), ClusterFloat(base, 5u), ClusterFloat(base, 6u));
    vec3 fwd   = vec3(ClusterFloat(base, 7u), ClusterFloat(base, 8u), ClusterFloat(base, 9u));
    float tanX = ClusterFloat(base, 10u), tanY = ClusterFloat(base, 11u);
    float logScale = ClusterFloat(base, 12u), near = ClusterFloat(base, 13u);
    float z = max(dot(rel, fwd), near);
    vec2 ndc = vec2(dot(rel, right) / (z * tanX), dot(rel, up) / (z * tanY));
    uint tx = uint(clamp(floor((clamp(ndc.x, -1.0, 1.0) * 0.5 + 0.5) * float(CLUSTER_TILES_X)), 0.0, float(CLUSTER_TILES_X - 1u)));
    uint ty = uint(clamp(floor((clamp(-ndc.y, -1.0, 1.0) * 0.5 + 0.5) * float(CLUSTER_TILES_Y)), 0.0, float(CLUSTER_TILES_Y - 1u)));
    uint tz = uint(clamp(floor(log(z / near) * logScale), 0.0, float(CLUSTER_SLICES - 1u)));
    return (tz * CLUSTER_TILES_Y + ty) * CLUSTER_TILES_X + tx;
}

// =============================================================================
// HARDWARE RAY TRACED SHADOWS
// =============================================================================
// How much of the light arrives, by colour.
vec3 TraceShadowRay(vec3 worldPos, vec3 N, vec3 V, vec3 rayDir, float maxDistance, float distToCam, uint materialId, uint cullMask) {
    // No scene in the TLAS this frame (it may still reference freed BLASes): unshadowed.
    if (pc.clusterParams.w < 0.5) return vec3(1.0);
    // Surface normal facing relative to camera view
    float NdotV = max(dot(N, V), 0.0);
    
    // Scale bias linearly with distance, plus an extra push for surfaces facing away/grazing camera view
    float distBias = max(1.0, distToCam * 0.05); // Base multiplier grows with camera distance
    float angleBias = 1.0 + (1.0 - NdotV) * 2.0;  // Up to 3x push for grazing angles
    
    float normalCoeff = 0.05 * distBias * angleBias;
    float dirCoeff    = 0.02 * distBias;

    // Foliage (id 13: grass blades & leaf canopies) sits rooted right against/slightly inside the terrain TLAS mesh;
    // lifting shadow origins by a 26 cm ground-clearance floor prevents false planet-floor self-shadowing up close
    // while preserving crisp shadows from characters, trees, rocks, and buildings!
    if (materialId == 13u) {
        normalCoeff = max(normalCoeff, 0.26);
        dirCoeff    = max(dirCoeff, 0.12);
    }

    vec3 rayOrigin = worldPos + (N * normalCoeff) + (rayDir * dirCoeff);

    // Use pure hardware-opaque traversal (zero candidate-triangle loop) beyond 45 m or on foliage/grass where
    // colored glass transmission shadows are invisible; keep full multi-pane glass shadows up close (< 45 m).
    float rayFar = max(maxDistance - (dirCoeff * 2.0), 0.0);
    if (distToCam > 45.0 || materialId == 13u) {
        return LightThroughOpaqueMasked(rayOrigin, 0.001, rayDir, rayFar, cullMask);
    }
    return LightThroughMasked(rayOrigin, 0.001, rayDir, rayFar, cullMask);
}

// =============================================================================
// MAIN EXECUTION PASS
// =============================================================================
// How bright a lamp is on a surface if nothing is in the way.
float Strength(DirectLight light, vec3 p, vec3 n) {
    vec3 way = light.position.xyz - p;
    float dist = length(way);
    if (dist > light.direction.w || dist < 1e-4) return 0.0;
    float cone = light.position.w < 1.5 ? 1.0 : clamp((dot(-way / dist, normalize(light.direction.xyz)) - light.params.y) / max(light.params.x - light.params.y, 1e-4), 0.0, 1.0);
    return max(light.color.r, max(light.color.g, light.color.b)) * light.color.a * RangeFalloff(dist, light.direction.w) * cone * max(dot(n, way / dist), 0.0);
}

// The strength of the weakest of the `most` (4 at the most) strongest lamps in a list.
float StrengthFrom(int most, uint first, uint count, vec3 p, vec3 n) {
    vec4 best = vec4(0.0);
    for (uint i = 0u; i < count; i++) {
        float s = Strength(u_LightBuffer.lights[u_Clusters[first + i]], p, n);
        for (int k = 0; k < 4; k++) if (s > best[k]) { float weaker = best[k]; best[k] = s; s = weaker; }
    }
    return best[clamp(most, 1, 4) - 1];
}

void main() {
    ivec2 pixelCoord = ivec2(gl_FragCoord.xy);
    vec2 uv = gl_FragCoord.xy / vec2(textureSize(u_DepthMap, 0));
    float depth = texelFetch(u_DepthMap, pixelCoord, 0).r;
    float depthGrad = fwidth(depth); // uniform control flow (required by GLSL/SPIR-V & Mesa lavapipe)

    // Background / Sky Handling (reversed Z: nothing drawn leaves the cleared 0)
    if (depth <= 0.0) {
        out_Color = texelFetch(u_RT0, pixelCoord, 0);
        vec3 viewDir = normalize(FromCamera(uv, 1.0));
        // Origin-tiered far-planet SPOM fallback: single-scalar gate (no short-circuit &&/|| between SSBO loads
        // so spirv-opt/nir_opt_sink cannot sink a second SSBO load into an empty-exec-mask block on Mesa lavapipe).
        if (u_Air.spomSunColor.a > 0.5) {
            vec3 spomColor;
            if (TracePlanetSpom(viewDir, spomColor)) {
                if (any(isnan(spomColor)) || any(isinf(spomColor))) spomColor = vec3(0.0);
                out_Color = vec4(spomColor * pc.ambientFallback.w, 1.0);
                return;
            }
        }
        if (max(u_Air.sunLight.a, u_Air.space.w) > 0.5) {
            vec3 below = normalize(FromCamera(uv + vec2(0.0, 1.0 / float(textureSize(u_DepthMap, 0).y)), 1.0));
            out_Color.rgb += min(SkyRadiance(viewDir, length(below - viewDir)) * pc.ambientFallback.w, vec3(60000.0)); // as much as the picture can hold
        }
        return;
    }

    vec3 debugColor = vec3(0.0);
    vec3 albedo   = texelFetch(u_RT0, pixelCoord, 0).rgb;
    vec3 N        = normalize(texelFetch(u_RT1, pixelCoord, 0).rgb * 2.0 - 1.0);
    vec3 fromCamera = FromCamera(uv, depth);
    vec3 worldPos = pc.cameraPos.xyz + fromCamera;
    vec3 V = normalize(-fromCamera);
    float distToCam = length(fromCamera);

    // Material: per-pixel roughness / specular / SSS from the g-buffer, the rest from the LUT row of the material ID.
    vec4 surface = texelFetch(u_RT2, pixelCoord, 0);
    float viewRoughness = texelFetch(u_RT1, pixelCoord, 0).a;
    uint materialId = min(uint(surface.b * 255.0 + 0.5), 15u);
    SurfaceLighting lut = u_Lut.surfaces[materialId];
    float specular = surface.g;
    float translucency = surface.a;
    float NdotV = max(dot(N, V), 0.0);

    // View-dependent roughness: rougher toward grazing angles, by the pixel's coefficient.
    float roughness = max(surface.r, 0.04);
    roughness = mix(roughness, 1.0, viewRoughness * (1.0 - NdotV) * (1.0 - NdotV));

    // Metalness lives in the LUT; the pixel's specular scales it, so mud or blood (low specular) on metal turns diffuse.
    float metal = lut.specular.a * clamp(specular, 0.0, 1.0);
    float diffuseWeight = mix(1.0, lut.params.y, metal);
    vec3 F0 = mix(0.08 * specular * lut.specular.rgb, albedo * specular, lut.specular.a);
    float fresnelStrength = lut.params.x;
    bool hasSpecular = dot(F0, vec3(1.0)) > 1e-4;
    float shininess = clamp(2.0 / (roughness * roughness * roughness * roughness) - 2.0, 1.0, 2048.0);

    // Tree/bush canopy leaves write viewRoughness > 0.2 (grass writes 0.0) so hardware RT skips MaskCanopy (0x02) on
    // canopy pixels — eliminating opaque leaf-card self-shadow cutouts AND speeding up forest shadow ray traversal
    // while preserving full tree shadows cast onto grass, ground, trunks, and characters!
    bool isCanopyLeaf = (materialId == 13u && viewRoughness > 0.2);
    uint shadowMask = isCanopyLeaf ? 0xFDu : 0xFFu;

    // Sub-surface scattering: light wraps past the terminator, tinted by the LUT's scatter colour.
    float wrap = translucency * lut.scatter.a;

    // 1. EVALUATE DIRECT LIGHTING
    // Directional lights touch every pixel; point and spot lights come from the pixel's cluster only.
    vec3 directAccumulation = vec3(0.0);
    uint clusterBase = uint(pc.cameraForward.w);
    uint dirCount = min(u_Clusters[clusterBase], CLUSTER_MAX_DIR);
    uint cluster = FindCluster(clusterBase, worldPos);
    uint clusterOffset = u_Clusters[clusterBase + CLUSTER_BASE + cluster * 2u];
    uint clusterCount = u_Clusters[clusterBase + CLUSTER_BASE + cluster * 2u + 1u];
    // On slower cards only the strongest lamps get a shadow ray. The others add so little that it hardly shows.
    int shadowed = int(pc.cameraPos.w);
    float enough = 0.0;
    if (int(clusterCount) > shadowed) enough = StrengthFrom(shadowed, clusterBase + CLUSTER_INDEX_BASE + clusterOffset, clusterCount, worldPos, N);
    for (uint li = 0u; li < dirCount + clusterCount; ++li) {
        uint lightIndex = li < dirCount
            ? u_Clusters[clusterBase + CLUSTER_DIR_BASE + li]
            : u_Clusters[clusterBase + CLUSTER_INDEX_BASE + clusterOffset + (li - dirCount)];
        if (lightIndex >= u_Counts.activeLightCount) continue;
        DirectLight light = u_LightBuffer.lights[lightIndex];
        uint lightType = uint(light.position.w);

        vec3 L;
        float attenuation = 1.0;
        float maxDistance = 10000.0; // Arbitrary high distance for directional rays

        if (lightType == 0) { // Directional Light
            L = normalize(-light.direction.xyz);
            maxDistance = distToCam < 80.0 ? 220.0 : (distToCam < 250.0 ? 500.0 : 2000.0);
        } 
        else if (lightType == 1) { // Point Light
            vec3 lightVec = light.position.xyz - worldPos;
            float dist = length(lightVec);
            if (dist > light.direction.w) continue;

            L = lightVec / dist;
            maxDistance = dist;
            attenuation = RangeFalloff(dist, light.direction.w);
        } 
        else if (lightType == 2) { // Spot Light
            vec3 lightVec = light.position.xyz - worldPos;
            float dist = length(lightVec);
            if (dist > light.direction.w) continue;

            L = lightVec / dist;
            maxDistance = dist;
            attenuation = RangeFalloff(dist, light.direction.w);

            float theta = dot(-L, normalize(light.direction.xyz));
            float epsilon = light.params.x - light.params.y;
            float spotIntensity = clamp((theta - light.params.y) / epsilon, 0.0, 1.0);
            attenuation *= spotIntensity;
        }

        vec3 radiance = light.color.rgb * light.color.a * attenuation;
        // Early backface & negligible-radiance culling: skip RT shadow ray if facing away or at negligible falloff tail
        float NdotLRaw = dot(N, L);
        float NdotL = max(NdotLRaw, 0.0);
        float wrapped = wrap > 0.0 ? max((NdotLRaw + wrap) / (1.0 + wrap), 0.0) : NdotL;
        vec3 shadowFactor = vec3(0.0);

        float radPeak = max(radiance.r, max(radiance.g, radiance.b));
        if ((wrapped > 0.0 || isCanopyLeaf) && (lightType == 0u || radPeak * max(wrapped, 0.25) > 0.004)) {
            bool farGrass = (materialId == 13u && !isCanopyLeaf && distToCam > 55.0);
            if (farGrass) {
                shadowFactor = vec3(1.0);
            } else if (li == 0u && lightType == 0u) {
                // Edge-exact half-res RT shadow upsample:
                // 1) Even-even pixels (25%) are the EXACT pixels traced by sun_shadow.comp -> reuse directly with 0 RT rays!
                // 2) Uniform depth-continuous 2x2 tiles (~70% more) reuse s00 directly using fwidth(depth) so flat grazing
                //    roads/floors stay on the fast path while true silhouette & shadow edges (~5%) refine at native 1080p!
                ivec2 halfSize = textureSize(u_SunShadow, 0);
                ivec2 fullSize = textureSize(u_DepthMap, 0);
                ivec2 h00 = min(pixelCoord >> 1, halfSize - 1);
                vec4 s00 = texelFetch(u_SunShadow, h00, 0);
                if (((pixelCoord.x | pixelCoord.y) & 1) == 0 && s00.a > 0.5) {
                    shadowFactor = s00.rgb;
                } else {
                    ivec2 h10 = min(h00 + ivec2(1, 0), halfSize - 1);
                    ivec2 h01 = min(h00 + ivec2(0, 1), halfSize - 1);
                    ivec2 h11 = min(h00 + ivec2(1, 1), halfSize - 1);
                    vec4 s10 = texelFetch(u_SunShadow, h10, 0);
                    vec4 s01 = texelFetch(u_SunShadow, h01, 0);
                    vec4 s11 = texelFetch(u_SunShadow, h11, 0);
                    bool allValid = min(min(s00.a, s10.a), min(s01.a, s11.a)) > 0.5;
                    vec3 sMax = max(max(s00.rgb, s10.rgb), max(s01.rgb, s11.rgb));
                    vec3 sMin = min(min(s00.rgb, s10.rgb), min(s01.rgb, s11.rgb));
                    vec3 sDiff = sMax - sMin;
                    bool uniformShadow = max(sDiff.r, max(sDiff.g, sDiff.b)) < 0.06;
                    bool depthOk = false;
                    if (allValid && uniformShadow) {
                        float d00 = texelFetch(u_DepthMap, min(h00 * 2, fullSize - 1), 0).r;
                        float d10 = texelFetch(u_DepthMap, min(h10 * 2, fullSize - 1), 0).r;
                        float d01 = texelFetch(u_DepthMap, min(h01 * 2, fullSize - 1), 0).r;
                        float d11 = texelFetch(u_DepthMap, min(h11 * 2, fullSize - 1), 0).r;
                        float dTol = max(depthGrad * 3.5, depth * 0.05) + 1e-5;
                        depthOk = max(max(abs(depth - d00), abs(depth - d10)), max(abs(depth - d01), abs(depth - d11))) <= dTol;
                    }
                    shadowFactor = depthOk ? s00.rgb : TraceShadowRay(worldPos, N, V, L, maxDistance, distToCam, materialId, shadowMask);
                }
            } else {
                bool traced = lightType == 0u || enough <= 0.0 || Strength(light, worldPos, N) >= enough;
                shadowFactor = traced ? TraceShadowRay(worldPos, N, V, L, maxDistance, distToCam, materialId, shadowMask) : vec3(1.0);
            }
        }

        // Sunlight comes through the planet's air: redder and weaker when low, gone once the planet is in the way.
        // Uses camera-relative (u_Air.camera.xyz + fromCamera) to stay exact even on 6,371 km Earth-scale planets!
        if (float(lightType == 0u) * u_Air.sunLight.a > 0.5) {
            vec3 fromCentre = u_Air.camera.xyz + fromCamera;
            float r = length(fromCentre);
            radiance *= SunThroughAir(r, dot(fromCentre / max(r, 1.0), L));
        }
        vec3 seaSun = SeaLeavesSun(worldPos, L);
        if (lightType == 0 && materialId != WATER) radiance *= seaSun;
        // Diffuse, plus the scattered light past the plain N.L, tinted by the LUT's scatter colour.
        vec3 diffuse = vec3(NdotL) + max(wrapped - NdotL, 0.0) * lut.scatter.rgb;
        vec3 directShade = diffuse * shadowFactor;
        if (isCanopyLeaf && translucency > 0.01) {
            // Fast backlit canopy translucency + soft dappled transmission through shadowed leaves (tree/bush canopies only)
            float backLit = pow(clamp(dot(V, -L), 0.0, 1.0), 3.0) * 0.42 + 0.14;
            directShade += lut.scatter.rgb * (translucency * backLit) * mix(vec3(0.28), vec3(1.0), shadowFactor);
        }
        directAccumulation += albedo * radiance * directShade * diffuseWeight;

        if (hasSpecular && NdotL > 0.0 && any(greaterThan(shadowFactor, vec3(0.0)))) {
            // Normalised Blinn-Phong highlight with Schlick fresnel; F0 already carries the pixel's specular.
            vec3 H = normalize(L + V);
            float spec = pow(max(dot(N, H), 0.0), shininess) * (shininess + 8.0) / 25.1327;
            float f = pow(1.0 - max(dot(V, H), 0.0), 5.0) * fresnelStrength;
            vec3 F = F0 + (vec3(1.0) - F0) * f;
            directAccumulation += F * spec * radiance * NdotL * shadowFactor;
        }
    }

    // Lamps on the other side of a wormhole, whose light comes out of its mouth.
    uint mouthSet = uint(u_ProbePlaces.look.z);
    ivec2 mouths = MouthsOn(mouthSet, 1);
    for (int mouth = mouths.x; mouth < mouths.x + mouths.y; mouth++)
        for (int i = 0; i < int(u_Mouths[mouthSet].mouths[mouth].ambient.w); i++) {
            Shine shine;
            if (!MouthShine(mouthSet, mouth, i, worldPos, shine)) continue;
            float facing = dot(N, shine.way), NdotL = max(facing, 0.0), wrapped = max((facing + wrap) / (1.0 + wrap), 0.0);
            if (wrapped <= 0.0) continue;
            vec3 arrives = shine.light * TraceShadowRay(worldPos, N, V, shine.way, shine.far, distToCam, materialId, shadowMask);
            if (arrives == vec3(0.0)) continue;
            arrives *= TraceShadowRay(shine.from, shine.back, shine.back, shine.back, shine.farBack, 0.0, 0u, 0xFFu);
            directAccumulation += albedo * arrives * (vec3(NdotL) + max(wrapped - NdotL, 0.0) * lut.scatter.rgb) * diffuseWeight;
            if (hasSpecular && NdotL > 0.0) {
                vec3 H = normalize(shine.way + V);
                float spec = pow(max(dot(N, H), 0.0), shininess) * (shininess + 8.0) / 25.1327, f = pow(1.0 - max(dot(V, H), 0.0), 5.0) * fresnelStrength;
                directAccumulation += (F0 + (vec3(1.0) - F0) * f) * spec * arrives * NdotL;
            }
        }

    // 2. INDIRECT (AMBIENT) LIGHTING: what the probes know, and else what the sky gives.
    vec3 ambient = pc.ambientFallback.rgb, bounced;
    if (u_ProbePlaces.skyLight.a > 0.5) {
        vec3 open = u_ProbePlaces.skyLight.rgb * mix(0.15, 0.7, clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
        // Far ground has the sky over it, and is as dark as it is. Near by there may be a roof that isn't known yet, so that gets no
        // more than the sky would give.
        ambient = mix(min(ambient, open), open, smoothstep(0.7, 1.0, distToCam / (u_ProbePlaces.look.x * float(1 << PROBE_LEVELS))));
        if (materialId != WATER) ambient *= SeaLeavesSky(worldPos);
    }
    // Skip expensive 3D probe SSBO fetches past 110 m in open daylight (outdoor hills use fast sky ambient!)
    if (pc.clusterParams.z > 0.5 && (distToCam < 110.0 || u_ProbePlaces.skyLight.a <= 0.5)) {
        float known = ProbeLight(worldPos, N, bounced);
        ambient = mix(ambient, bounced / PI, known);
    }
    vec3 indirectLighting = albedo * ambient * diffuseWeight;

    // 3. COMPOSITE DIRECT + INDIRECT
    // debugColor = N * 0.5 + 0.5;
    // debugColor = albedo;
    // debugColor = directAccumulation;
    // debugColor = indirectLighting;
    debugColor = directAccumulation + indirectLighting + albedo * GlowOf(texelFetch(u_RT0, pixelCoord, 0).a);
    // Physical aerial perspective, planetary cloud layer, and cloud shadows (0 extra passes; crisp up close, rich from air & orbit!)
    if (u_Air.sunLight.a * step(1.0, distToCam) > 0.5)
        debugColor = ApplyAerialPerspectiveAndClouds(debugColor, fromCamera, distToCam);
    // Guard against any NaN/Inf pixel from G-buffer geometry poisoning the 7-mip bloom pyramid & blacking out the frame!
    if (any(isnan(debugColor)) || any(isinf(debugColor))) debugColor = vec3(0.0);
    // Linear HDR, pre-exposed (Fox Engine style: fp16 keeps precision where the image lives); tonemap.frag resolves it.
    out_Color = vec4(debugColor * pc.ambientFallback.w, 1.0);
}
