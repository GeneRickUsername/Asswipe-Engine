#version 460

// Enable Ray Query extension for inline hardware raytracing
#extension GL_EXT_ray_query : require

// =============================================================================
// SET 0: G-BUFFER SAMPLERS & SHADING DATA
// =============================================================================
// MGSV / Fox Engine g-buffer (see Assets/Prototypes/Materials/SurfaceLighting.yml):
layout(set = 0, binding = 0) uniform sampler2D u_RT0;      // RGB albedo, A opacity / transmittance
layout(set = 0, binding = 1) uniform sampler2D u_RT1;      // RGB world normal, A view-dependent roughness coefficient
layout(set = 0, binding = 2) uniform sampler2D u_RT2;      // R roughness, G specular, B material ID, A SSS translucency
layout(set = 0, binding = 3) uniform sampler2D u_DepthMap; // 32-bit float, reversed Z (1 = near, 0 = far / sky)

#define KEPT_PROBES 4
#define KEPT_BLOCKS 14
#include "probes.glsl"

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

// The live light probes (LiveLightPass.cs), in grids nested round the camera.
#include "live_probes.glsl"
layout(std430, set = 0, binding = 9) readonly buffer LiveProbes { vec4 u_LiveSh[]; };
layout(std430, set = 0, binding = 10) readonly buffer LivePlaced { LiveLevel u_LiveLevels[]; };

// The planet's sky (AtmospherePass.cs, atmosphere.comp: keep the uv mappings in step). sunLight.a = 0: no air.
struct SkyBody {
    vec4 place;     // xyz from the camera, w radius (thousands of km)
    vec4 color;     // rgb, w: 0 lit by the sun, 1 a star, 2 the one we stand on
    vec4 turned;    // from its own axes to the world's
};
layout(std430, set = 0, binding = 11) readonly buffer AtmosphereParams {
    vec4 camera;    // xyz camera from the planet centre, w ground radius
    vec4 rayleigh;
    vec4 mie;
    vec4 sun;       // xyz direction to the sun, w top of the air (radius)
    vec4 sunLight;  // rgb sunlight above the air, a = enabled
    vec4 quality;   // x sky view width, y height
    vec4 centre;    // xyz planet centre
    vec4 toStars;   // the turn from the world's axes to those of the stars
    vec4 spaceLight; // rgb sunlight here, without air
    vec4 space;     // x bodies, y how bright the stars are, z glint of far planets, w = enabled
    SkyBody bodies[16];
} u_Air;
layout(std430, set = 0, binding = 12) readonly buffer AtmosphereTransmittance { vec4 u_Transmittance[]; };
layout(std430, set = 0, binding = 13) readonly buffer AtmosphereSky { vec4 u_Sky[]; };

// =============================================================================
// SET 1: RAY TRACING ACCELERATION STRUCTURE
// =============================================================================
// Replaces u_SpotShadowMapArray and u_PointShadowMapArray
layout(set = 1, binding = 0) uniform accelerationStructureEXT u_TopLevelAS;

// =============================================================================
// PUSH CONSTANTS & OUTPUTS
// =============================================================================
layout(push_constant) uniform PushConstants {
    mat4 invViewProj;
    vec4 cameraPos;       // w = lamps that throw shadows at one place, the strongest ones (1024: all of them)
    vec4 cameraForward;   // xyz forward, w = this frame's first uint in u_Clusters
    vec4 clusterParams;   // x slice scale, y near, z = 1 when the live probes are on, w = 1 when the TLAS may be traced
    vec4 ambientFallback; // rgb ambient outside the probe grids, w = exposure (linear scale, applied here: pre-exposed HDR)
} pc;

layout(location = 0) out vec4 out_Color;

// Reconstruct World Position from native hardware depth buffer
// Distance falloff, windowed to reach 0 at the light's range, so culling a light past its range leaves no hard edge.
float RangeFalloff(float dist, float range) {
    float x = dist / max(range, 1e-4);
    float window = clamp(1.0 - x * x * x * x, 0.0, 1.0);
    return window * window / (1.0 + 0.09 * dist + 0.032 * dist * dist);
}

vec3 ReconstructWorldPos(vec2 uv, float depth) {
    vec4 clipPos = vec4(uv * 2.0 - 1.0, depth, 1.0);
    vec4 worldPos = pc.invViewProj * clipPos;
    return worldPos.xyz / worldPos.w;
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
// LIVE PROBE AMBIENT (L1 SH probes, validity-weighted trilinear)
// =============================================================================
// A grid fades into the next one over this many probes at its edge, or over this share of its half size on an axis too thin
// for that.
const float LIVE_EDGE_BLEND = 4.0;
const float LIVE_EDGE_BLEND_SHARE = 0.4;

// How much of the ambient comes from a grid at a sample point: 1 inside it, 0 at its edge. Measured from the camera, not from
// the grid: the grid moves in whole cells, so a weight measured from it would step as the camera moves.
float LiveWeight(vec3 samplePos, float spacing) {
    // The outermost probe centres are at least this far from the camera, wherever it is in its cell.
    vec3 halfSize = (vec3(LIVE_DIMS) * 0.5 - 1.5) * spacing;
    vec3 blend = min(vec3(LIVE_EDGE_BLEND * spacing), halfSize * LIVE_EDGE_BLEND_SHARE);
    vec3 inside = clamp((halfSize - abs(samplePos - pc.cameraPos.xyz)) / blend, 0.0, 1.0);
    return smoothstep(0.0, 1.0, min(inside.x, min(inside.y, inside.z)));
}

// Irradiance at a surface from one grid; returns how much of it to use (0 outside, or where nothing is traced yet).
float SampleLevel(int level, vec3 worldPos, vec3 n, out vec3 irradiance) {
    irradiance = vec3(0.0);
    float spacing = u_LiveLevels[level].origin.w;
    if (spacing <= 0.0) return 0.0;
    // Nudge along the normal so the surface does not sit between probes inside and outside its own wall.
    vec3 samplePos = worldPos + n * spacing * 0.5;
    float edge = LiveWeight(samplePos, spacing);
    if (edge <= 0.0) return 0.0;
    vec3 f = samplePos / spacing - 0.5;
    ivec3 b = ivec3(floor(f));
    vec3 w = f - vec3(b);
    float total = 0.0;
    for (int i = 0; i < 8; i++) {
        ivec3 o = ivec3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
        ivec3 cell = b + o;
        uint probe = LiveProbe(level, cell) * 4u;
        vec4 l0 = u_LiveSh[probe], lx = u_LiveSh[probe + 1u], ly = u_LiveSh[probe + 2u], lz = u_LiveSh[probe + 3u];
        if (vec3(lx.w, ly.w, lz.w) != vec3(cell)) continue;
        vec3 ww = mix(1.0 - w, w, vec3(o));
        // Probes inside geometry (low validity) and behind the surface count for less.
        vec3 toProbe = (vec3(cell) + 0.5) * spacing - worldPos;
        float facing = clamp(dot(normalize(toProbe + n * 1e-3), n) * 0.5 + 0.6, 0.05, 1.0);
        float weight = (ww.x * ww.y * ww.z + 1e-4) * facing * max(l0.w * l0.w, 0.02);
        // E(n) = pi * L00 * Y00 + (2 pi / 3) * L1 . Y1(n)
        vec3 l1 = lx.rgb * n.x + ly.rgb * n.y + lz.rgb * n.z;
        irradiance += max(3.141593 * 0.282095 * l0.rgb + 2.094395 * 0.488603 * l1, vec3(0.0)) * weight;
        total += weight;
    }
    if (total <= 0.0) return 0.0;
    irradiance /= total;
    return edge;
}

// A grid's share of what the finer ones have left.
void AddLive(int level, vec3 worldPos, vec3 n, inout vec3 live, inout float rest) {
    vec3 irradiance;
    float weight = SampleLevel(level, worldPos, n, irradiance);
    live += irradiance / 3.14159265 * (rest * weight);
    rest *= 1.0 - weight;
}

// =============================================================================
// ATMOSPHERE
// =============================================================================
const float PI = 3.14159265359;
const float SUN_RADIUS = 0.00465; // the sun's angular radius (radians)

// Sunlight left after the air, seen from radius r toward a direction mu (cosine from straight up); 0 behind the planet.
vec3 SunThroughAir(float r, float mu) {
    float ground = u_Air.camera.w, top = u_Air.sun.w;
    r = max(r, ground + 1.0);
    // The planet's edge, softened by the width of the sun.
    float horizon = -sqrt(max(0.0, (r - ground) * (r + ground))) / r;
    float visible = smoothstep(horizon - SUN_RADIUS, horizon + SUN_RADIUS, mu);
    if (visible <= 0.0) return vec3(0.0);
    mu = max(mu, horizon);
    if (r > top) {
        // Seen from above the air: move to where the ray enters it, if it does.
        float disc = r * r * (mu * mu - 1.0) + top * top;
        if (mu >= 0.0 || disc <= 0.0) return vec3(visible);
        float t = -r * mu - sqrt(disc);
        mu = (r * mu + t) / top;
        r = top;
    }
    float H = sqrt(max(0.0, (top - ground) * (top + ground)));
    float rho = sqrt(max(0.0, (r - ground) * (r + ground)));
    float d = max(0.0, -r * mu + sqrt(max(0.0, r * r * (mu * mu - 1.0) + top * top)));
    float dMin = top - r, dMax = rho + H;
    ivec2 size = ivec2(256, 64);
    vec2 f = clamp(vec2((d - dMin) / max(dMax - dMin, 1e-3), rho / max(H, 1e-3)), 0.0, 1.0) * vec2(size - 1);
    ivec2 a = ivec2(f), b = min(a + 1, size - 1);
    vec2 w = f - vec2(a);
    vec3 low = mix(u_Transmittance[a.y * size.x + a.x].rgb, u_Transmittance[a.y * size.x + b.x].rgb, w.x);
    vec3 high = mix(u_Transmittance[b.y * size.x + a.x].rgb, u_Transmittance[b.y * size.x + b.x].rgb, w.x);
    return mix(low, high, w.y) * visible;
}

// =============================================================================
// STARS, PLANETS AND MOONS
// =============================================================================
vec3 Turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

uvec3 Shuffle(uvec3 v) {
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}
vec3 Random(ivec3 cell) { return vec3(Shuffle(uvec3(cell + 32768))) / 4294967295.0; }

// Smooth patches, for the face of a moon.
float Patches(vec3 p) {
    ivec3 cell = ivec3(floor(p));
    vec3 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float sum = 0.0;
    for (int i = 0; i < 8; i++) {
        ivec3 corner = ivec3(i & 1, (i >> 1) & 1, i >> 2);
        vec3 w = mix(1.0 - f, f, vec3(corner));
        sum += Random(cell + corner).x * w.x * w.y * w.z;
    }
    return sum;
}

// One star or none in every cell of a grid on a cube around us, drawn as wide as a pixel. More of them along the galaxy.
vec3 Stars(vec3 dir, float pixel) {
    const float CELLS = 72.0;
    dir = Turn(u_Air.toStars, dir);
    vec3 side = abs(dir);
    int face = side.x >= side.y && side.x >= side.z ? 0 : side.y >= side.z ? 1 : 2;
    float depth = dir[face];
    vec2 at = vec2(dir[(face + 1) % 3], dir[(face + 2) % 3]) / abs(depth);
    ivec2 cell = ivec2(floor((at * 0.5 + 0.5) * CELLS));
    ivec3 id = ivec3(cell, face * 2 + (depth > 0.0 ? 1 : 0));
    vec3 roll = Random(id), look = Random(id + ivec3(977, 353, 100));
    float band = dir.x * -0.868 + dir.y * 0.497;
    if (roll.z > 0.16 + 0.5 * exp(-band * band * 14.0)) return vec3(0.0);
    vec2 where = ((vec2(cell) + 0.12 + 0.76 * roll.xy) / CELLS) * 2.0 - 1.0;
    vec3 star;
    star[face] = sign(depth); star[(face + 1) % 3] = where.x; star[(face + 2) % 3] = where.y;
    float off = length(normalize(star) - dir) / max(pixel, 1e-6);
    if (off > 3.0) return vec3(0.0);
    float bright = 0.03 + 1.6 * pow(look.x, 9.0);
    vec3 tint = mix(vec3(1.0, 0.72, 0.5), vec3(0.68, 0.8, 1.0), look.y);
    return mix(tint, vec3(1.0), 0.45) * (bright * exp(-off * off * 1.4)) * u_Air.space.y;
}

// How much of a star still shows with a ball in the way (SkySight.Unblocked).
float Unblocked(vec3 star, float starRadius, vec3 blocker, float radius) {
    float distance = length(blocker);
    if (distance <= radius) return 0.0;
    vec3 toward = blocker / distance;
    if (dot(toward, star) <= 0.0) return 1.0;
    float apart = asin(min(1.0, length(cross(toward, star)))), wide = asin(radius / distance);
    float shows = clamp((apart - abs(wide - starRadius)) / (2.0 * min(wide, starRadius)), 0.0, 1.0);
    float most = min(1.0, wide * wide / (starRadius * starRadius));
    return 1.0 - most * (1.0 - shows * shows * (3.0 - 2.0 * shows));
}

// The nearest body along a ray: its light, and how much of the pixel it fills. Far planets are smaller than a pixel, so
// they are drawn a pixel wide and glint; that part fades by day as the stars do.
vec4 SpaceBodies(vec3 dir, float pixel, float night) {
    vec4 found = vec4(0.0);
    int count = int(u_Air.space.x), sun = -1;
    float nearest = 1e30;
    for (int i = 0; i < count; i++) if (u_Air.bodies[i].color.w == 1.0) sun = i;
    for (int i = 0; i < count; i++) {
        SkyBody body = u_Air.bodies[i];
        float distance = length(body.place.xyz);
        if (body.color.w == 2.0 || distance >= nearest) continue;
        vec3 toward = body.place.xyz / distance;
        float size = body.place.w / distance, along = dot(dir, toward);
        vec3 aside = dir - toward * along;
        float off = length(aside), drawn = max(size, pixel * 0.7);
        if (along <= 0.0 || off > drawn + pixel) continue;
        float fills = 1.0 - smoothstep(drawn - pixel * 0.5, drawn + pixel * 0.5, off);
        if (body.color.w == 1.0) { found = vec4(body.color.rgb * u_Air.spaceLight.rgb * 2.0, fills); nearest = distance; continue; }

        vec3 toSun = sun < 0 ? vec3(0.0) : u_Air.bodies[sun].place.xyz - body.place.xyz;
        float far = max(length(toSun), 1e-6);
        toSun /= far;
        // Sunlight gets weaker with the distance to the sun; ours is what it is here.
        float near = sun < 0 ? 0.0 : length(u_Air.bodies[sun].place.xyz) / far;
        vec3 light = body.color.rgb * u_Air.spaceLight.rgb / PI * near * near;
        if (size < pixel * 0.7) {
            float lit = 0.5 + 0.5 * dot(toSun, -toward), share = size / drawn;
            found = vec4(light * lit * share * share * u_Air.space.z * night, 0.0);
            found.rgb *= fills;
        } else {
            vec3 normal = aside / size;
            normal -= toward * sqrt(max(0.0, 1.0 - dot(normal, normal)));
            normal = normalize(normal);
            float shine = max(dot(normal, toSun), 0.0);
            float starRadius = sun < 0 ? 0.0 : u_Air.bodies[sun].place.w / far;
            for (int k = 0; k < count && shine > 0.0; k++)
                if (k != i && k != sun) shine *= Unblocked(toSun, starRadius, u_Air.bodies[k].place.xyz - body.place.xyz - normal * body.place.w, u_Air.bodies[k].place.w);
            vec3 own = Turn(vec4(-body.turned.xyz, body.turned.w), normal);
            float patches = Patches(own * 2.1 + 7.0) * 0.6 + Patches(own * 5.3) * 0.28 + Patches(own * 13.0) * 0.12;
            found = vec4(light * shine * mix(0.55, 1.35, smoothstep(0.32, 0.68, patches)), fills);
        }
        nearest = distance;
    }
    return found;
}

// The sky along a view ray, with the sun's disc. From above the air only the disc shows (the view from space is later).
// Everything beyond the air is behind what the air itself adds.
vec3 SkyRadiance(vec3 viewDir, float pixel) {
    bool air = u_Air.sunLight.a > 0.5, space = u_Air.space.w > 0.5;
    if (!air) {
        vec4 body = SpaceBodies(viewDir, pixel, 1.0);
        return body.rgb * (body.a > 0.0 ? body.a : 1.0) + Stars(viewDir, pixel) * (1.0 - body.a);
    }

    float ground = u_Air.camera.w, top = u_Air.sun.w;
    float r = max(length(u_Air.camera.xyz), ground + 0.5);
    vec3 up = normalize(u_Air.camera.xyz);
    float mu = clamp(dot(viewDir, up), -1.0, 1.0);
    vec3 sky = vec3(0.0);
    if (r < top) {
        float beta = acos(clamp(sqrt(max(0.0, (r - ground) * (r + ground))) / r, 0.0, 1.0));
        float horizon = PI - beta;
        float zenith = acos(mu);
        float v = zenith < horizon
            ? (1.0 - sqrt(max(0.0, 1.0 - zenith / horizon))) * 0.5
            : sqrt(clamp((zenith - horizon) / max(beta, 1e-4), 0.0, 1.0)) * 0.5 + 0.5;
        // Compass angle between the view and the sun.
        vec3 flatView = viewDir - up * mu;
        vec3 flatSun = u_Air.sun.xyz - up * dot(u_Air.sun.xyz, up);
        float lengths = length(flatView) * length(flatSun);
        float azimuth = lengths > 1e-6 ? acos(clamp(dot(flatView, flatSun) / lengths, -1.0, 1.0)) : 0.0;
        float x = sqrt(azimuth / PI);

        ivec2 size = ivec2(u_Air.quality.xy);
        vec2 f = clamp(vec2(x, v), 0.0, 1.0) * vec2(size - 1);
        ivec2 a = ivec2(f), b = min(a + 1, size - 1);
        vec2 w = f - vec2(a);
        vec3 low = mix(u_Sky[a.y * size.x + a.x].rgb, u_Sky[a.y * size.x + b.x].rgb, w.x);
        vec3 high = mix(u_Sky[b.y * size.x + a.x].rgb, u_Sky[b.y * size.x + b.x].rgb, w.x);
        sky = mix(low, high, w.y) * u_Air.sunLight.rgb;
    }
    float angle = length(viewDir - u_Air.sun.xyz);
    float disc = 1.0 - smoothstep(SUN_RADIUS * 0.85, SUN_RADIUS * 1.15, angle);
    vec3 through = disc > 0.0 || space ? SunThroughAir(r, mu) : vec3(0.0);
    vec3 beyond = space ? vec3(0.0) : disc * u_Air.sunLight.rgb * 2.0; // the sun is one of the bodies
    if (space) {
        // Bright sky drowns out stars.
        float night = exp(-dot(sky, vec3(0.2126, 0.7152, 0.0722)) * 60.0);
        vec4 body = SpaceBodies(viewDir, pixel, night);
        beyond = body.rgb * (body.a > 0.0 ? body.a : 1.0) + Stars(viewDir, pixel) * ((1.0 - body.a) * night);
    }
    return sky + beyond * through;
}

// =============================================================================
// HARDWARE RAY TRACED SHADOWS
// =============================================================================
float TraceShadowRay(vec3 worldPos, vec3 N, vec3 V, vec3 rayDir, float maxDistance, float distToCam) {
    // No scene in the TLAS this frame (it may still reference freed BLASes): unshadowed.
    if (pc.clusterParams.w < 0.5) return 1.0;
    // Surface normal facing relative to camera view
    float NdotV = max(dot(N, V), 0.0);
    
    // Scale bias linearly with distance, plus an extra push for surfaces facing away/grazing camera view
    float distBias = max(1.0, distToCam * 0.05); // Base multiplier grows with camera distance
    float angleBias = 1.0 + (1.0 - NdotV) * 2.0;  // Up to 3x push for grazing angles
    
    float normalCoeff = 0.05 * distBias * angleBias;
    float dirCoeff    = 0.02 * distBias;

    vec3 rayOrigin = worldPos + (N * normalCoeff) + (rayDir * dirCoeff);

    rayQueryEXT rayQuery;
    rayQueryInitializeEXT(
        rayQuery, 
        u_TopLevelAS, 
        gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT | gl_RayFlagsSkipClosestHitShaderEXT,
        0xFF,
        rayOrigin, 
        0.001,                             // Keep tMin small since rayOrigin was already moved
        rayDir, 
        maxDistance - (dirCoeff * 2.0)     // Adjust maxDistance proportionally
    );

    while (rayQueryProceedEXT(rayQuery)) {}

    return (rayQueryGetIntersectionTypeEXT(rayQuery, true) == gl_RayQueryCommittedIntersectionNoneEXT) ? 1.0 : 0.0;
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

    // Background / Sky Handling (reversed Z: nothing drawn leaves the cleared 0)
    if (depth <= 0.0) {
        out_Color = texelFetch(u_RT0, pixelCoord, 0);
        if (u_Air.sunLight.a > 0.5 || u_Air.space.w > 0.5) {
            vec3 viewDir = normalize(ReconstructWorldPos(uv, 1.0) - pc.cameraPos.xyz);
            vec3 below = normalize(ReconstructWorldPos(uv + vec2(0.0, 1.0 / float(textureSize(u_DepthMap, 0).y)), 1.0) - pc.cameraPos.xyz);
            out_Color.rgb += SkyRadiance(viewDir, length(below - viewDir)) * pc.ambientFallback.w;
        }
        return;
    }

    vec3 debugColor = vec3(0.0);
    vec3 albedo   = texelFetch(u_RT0, pixelCoord, 0).rgb;
    vec3 N        = normalize(texelFetch(u_RT1, pixelCoord, 0).rgb * 2.0 - 1.0);
    vec3 worldPos = ReconstructWorldPos(uv, depth);
    vec3 V = normalize(pc.cameraPos.xyz - worldPos);
    float distToCam = length(worldPos - pc.cameraPos.xyz);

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

        // Early backface culling: skip raytracing if the surface faces away from the light (and the scattering wrap)
        float NdotLRaw = dot(N, L);
        float NdotL = max(NdotLRaw, 0.0);
        float wrapped = wrap > 0.0 ? max((NdotLRaw + wrap) / (1.0 + wrap), 0.0) : NdotL;
        float shadowFactor = 0.0;

        if (wrapped > 0.0) {
            bool traced = lightType == 0u || enough <= 0.0 || Strength(light, worldPos, N) >= enough;
            shadowFactor = traced ? TraceShadowRay(worldPos, N, V, L, maxDistance, distToCam) : 1.0;
        }

        vec3 radiance = light.color.rgb * light.color.a * attenuation;
        // Sunlight comes through the planet's air: redder and weaker when low, gone once the planet is in the way.
        if (lightType == 0 && u_Air.sunLight.a > 0.5) {
            vec3 fromCentre = worldPos - u_Air.centre.xyz;
            float r = length(fromCentre);
            radiance *= SunThroughAir(r, dot(fromCentre / r, L));
        }
        // Diffuse, plus the scattered light past the plain N.L, tinted by the LUT's scatter colour.
        vec3 diffuse = vec3(NdotL) + max(wrapped - NdotL, 0.0) * lut.scatter.rgb;
        directAccumulation += albedo * radiance * diffuse * shadowFactor * diffuseWeight;

        if (hasSpecular && NdotL > 0.0 && shadowFactor > 0.0) {
            // Normalised Blinn-Phong highlight with Schlick fresnel; F0 already carries the pixel's specular.
            vec3 H = normalize(L + V);
            float spec = pow(max(dot(N, H), 0.0), shininess) * (shininess + 8.0) / 25.1327;
            float f = pow(1.0 - max(dot(V, H), 0.0), 5.0) * fresnelStrength;
            vec3 F = F0 + (vec3(1.0) - F0) * f;
            directAccumulation += F * spec * radiance * NdotL * shadowFactor;
        }
    }

    // 2. INDIRECT (AMBIENT) LIGHTING: the live grids from the finest out, as long as they are as fine as the light kept for the
    // space here; then that, then the sky.
    vec3 live = vec3(0.0), ambient = pc.ambientFallback.rgb;
    float rest = 1.0;
    bool probes = pc.clusterParams.z > 0.5;
    if (probes) AddLive(0, worldPos, N, live, rest);
    // Most pixels are well inside the inner grid and need nothing more.
    if (rest > 0.001) {
        vec3 kept;
        bool outside;
        float apart;
        bool found = KeptLight(worldPos, N, kept, outside, apart);
        for (int level = 1; probes && level < LIVE_LEVELS && rest > 0.001; level++) {
            if (found && u_LiveLevels[level].origin.w > apart) break;
            AddLive(level, worldPos, N, live, rest);
        }
        vec3 open = u_KeptBlocks.skyLight.rgb * mix(0.15, 0.7, clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
        if (found) ambient = kept / PI;
        // Open ground has the sky over it, and is as dark as it is. Where a block has nothing yet there may be a roof, so that
        // gets no more than the sky would give.
        else if (u_KeptBlocks.skyLight.a > 0.5) ambient = outside ? open : min(ambient, open);
    }
    ambient = live + ambient * rest;
    vec3 indirectLighting = albedo * ambient * diffuseWeight;

    // 3. COMPOSITE DIRECT + INDIRECT
    // debugColor = N * 0.5 + 0.5;
    // debugColor = albedo;
    // debugColor = directAccumulation;
    // debugColor = indirectLighting;
    debugColor = directAccumulation + indirectLighting;
    // Linear HDR, pre-exposed (Fox Engine style: fp16 keeps precision where the image lives); tonemap.frag resolves it.
    out_Color = vec4(debugColor * pc.ambientFallback.w, 1.0);
}
