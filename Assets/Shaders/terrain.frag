#version 450

layout(location = 0) in vec3 fragNormal;
layout(location = 1) in vec2 fragUV;
layout(location = 9) in vec3 fragPlanetPos;
layout(location = 2) in float fragHeightSample;
layout(location = 3) in float fragPrecipitation;
layout(location = 4) in float fragTemperature;
layout(location = 5) in vec3 fragSphereDir;
layout(location = 6) flat in uint fragBiomeOffset;
layout(location = 7) flat in uint fragBiomeCount;
layout(location = 8) flat in float fragSeaLevel;

layout(set = 0, binding = 0) uniform sampler2D heightmapTexture;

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
layout(set = 0, binding = 3) uniform sampler2DArray groundDetail;       // R colorB mask, G colorC mask, B grain, A roughness
layout(set = 0, binding = 4) uniform sampler2DArray groundNormalHeight; // RGB tangent normal, A height

layout(location = 0) out vec4 outAlbedo;
layout(location = 1) out vec4 outNormal;
layout(location = 2) out vec4 outMaterial;


vec2 sphereToEquirectangular(vec3 dir) {
    float u = 0.5 + (atan(dir.z, dir.x) / (2.0 * 3.14159265359));
    float v = 0.5 + (asin(clamp(dir.y, -1.0, 1.0)) / 3.14159265359);
    return vec2(u, v);
}

const float TILE_METERS = 4.0;           // matches GroundTextureGenerator.TileMeters
const uint ROCK_LAYER = 1u;              // GroundLayer.Rock
const vec3 ROCK_COLOR = vec3(0.42, 0.39, 0.36);
const vec3 ROCK_COLOR_B = vec3(0.55, 0.47, 0.38);
const vec3 ROCK_COLOR_C = vec3(0.45, 0.50, 0.32);

struct Ground {
    vec3 albedo;
    float roughness;
    float height;
    vec3 normalDelta; // planet space, added to the surface normal
};

struct Projection {
    vec3 weights;
    vec3 p;    // position in tiles
    vec3 dpdx;
    vec3 dpdy;
    float far; // 0 near, 1 where one tile is too small on screen to show
};

float hash21(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float valueNoise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash21(i), hash21(i + vec2(1.0, 0.0)), f.x),
               mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), f.x), f.y);
}

// One projection plane. To hide the repeat, a slow noise picks between shifted copies of the tile and blends
// neighbouring choices, keeping the copy with the higher surface on top.
void samplePlane(uint layer, vec2 uv, vec2 dx, vec2 dy, out vec4 detail, out vec4 normalHeight) {
    float choice = valueNoise(uv * 0.23) * 8.0;
    float index = floor(choice);
    vec2 offsetA = sin(vec2(3.0, 7.0) * index);
    vec2 offsetB = sin(vec2(3.0, 7.0) * (index + 1.0));

    vec4 nhA = textureGrad(groundNormalHeight, vec3(uv + offsetA, float(layer)), dx, dy);
    vec4 nhB = textureGrad(groundNormalHeight, vec3(uv + offsetB, float(layer)), dx, dy);
    float t = smoothstep(0.3, 0.7, fract(choice) + (nhB.a - nhA.a) * 0.3);

    normalHeight = mix(nhA, nhB, t);
    detail = mix(textureGrad(groundDetail, vec3(uv + offsetA, float(layer)), dx, dy),
                 textureGrad(groundDetail, vec3(uv + offsetB, float(layer)), dx, dy), t);
}

// Triplanar sample of one layer, tinted with three colors.
Ground sampleGround(uint layer, vec3 colorA, vec3 colorB, vec3 colorC, Projection proj) {
    vec4 detail = vec4(0.0);
    float height = 0.0;
    vec3 normalDelta = vec3(0.0);
    vec4 d, nh;

    if (proj.weights.x > 0.0) {
        samplePlane(layer, proj.p.zy, proj.dpdx.zy, proj.dpdy.zy, d, nh);
        vec2 n = nh.xy * 2.0 - 1.0;
        detail += d * proj.weights.x;
        height += nh.a * proj.weights.x;
        normalDelta += vec3(0.0, n.y, n.x) * proj.weights.x;
    }
    if (proj.weights.y > 0.0) {
        samplePlane(layer, proj.p.xz, proj.dpdx.xz, proj.dpdy.xz, d, nh);
        vec2 n = nh.xy * 2.0 - 1.0;
        detail += d * proj.weights.y;
        height += nh.a * proj.weights.y;
        normalDelta += vec3(n.x, 0.0, n.y) * proj.weights.y;
    }
    if (proj.weights.z > 0.0) {
        samplePlane(layer, proj.p.xy, proj.dpdx.xy, proj.dpdy.xy, d, nh);
        vec2 n = nh.xy * 2.0 - 1.0;
        detail += d * proj.weights.z;
        height += nh.a * proj.weights.z;
        normalDelta += vec3(n.x, n.y, 0.0) * proj.weights.z;
    }

    // Far away the pattern would read as a grid: fade to the layer's average (its smallest mip).
    detail = mix(detail, textureLod(groundDetail, vec3(0.5, 0.5, float(layer)), 16.0), proj.far);

    // A second, 16x larger copy varies brightness over tens of metres.
    vec2 coarseUv = proj.weights.y >= max(proj.weights.x, proj.weights.z) ? proj.p.xz
                  : (proj.weights.x >= proj.weights.z ? proj.p.zy : proj.p.xy);
    float coarse = texture(groundDetail, vec3(coarseUv / 16.0, float(layer))).b;

    Ground g;
    g.albedo = mix(mix(colorA, colorB, detail.r), colorC, detail.g);
    g.albedo *= (0.5 + detail.b) * (0.5 + coarse);
    g.roughness = clamp(0.85 + (detail.a - 0.5) * 0.5, 0.05, 1.0);
    g.height = height;
    g.normalDelta = normalDelta * (1.0 - proj.far);
    return g;
}

// Blend b over a by t, letting whichever surface stands higher show through first.
Ground heightBlend(Ground a, Ground b, float t) {
    float ha = a.height + (1.0 - t);
    float hb = b.height + t;
    float top = max(ha, hb) - 0.2;
    float wa = max(ha - top, 0.0);
    float wb = max(hb - top, 0.0);
    float k = wb / (wa + wb);

    Ground g;
    g.albedo = mix(a.albedo, b.albedo, k);
    g.roughness = mix(a.roughness, b.roughness, k);
    g.height = mix(a.height, b.height, k);
    g.normalDelta = mix(a.normalDelta, b.normalDelta, k);
    return g;
}

void main() {
    vec3 dir = normalize(fragSphereDir);
    vec2 uv = sphereToEquirectangular(dir);

    vec2 dx = dFdx(uv);
    vec2 dy = dFdy(uv);
    // If dx.x jumps by ~1.0 across the seam, wrap the derivative
    if (abs(dx.x) > 0.5) dx.x -= sign(dx.x);
    if (abs(dy.x) > 0.5) dy.x -= sign(dy.x);

    vec4 pixelClimate = textureGrad(heightmapTexture, uv, dx, dy);
    float height = pixelClimate.r;
    float precipitation = pixelClimate.g;
    float temperature = pixelClimate.b;

    float seaLevel = fragSeaLevel;
    if (height < seaLevel) {
        vec3 waterColor = mix(vec3(0.04, 0.15, 0.4), vec3(0.10, 0.40, 0.7), clamp(height / max(seaLevel, 1e-5), 0.0, 1.0));
        outAlbedo = vec4(waterColor, 1.0);
        outNormal = vec4(normalize(fragNormal) * 0.5 + 0.5, 0.0);     // A: view-dependent roughness (none)
        outMaterial = vec4(0.05, 0.5, 0.0, 0.0);                      // roughness, specular, material ID 0 (default), no SSS
        return;
    }

    // The two biomes closest to this climate; the ground blends between them near the border.
    vec2 climateCoords = vec2(precipitation, temperature);
    uint nearest = 0u, second = 0u;
    float nearestDistance = 1e10, secondDistance = 1e10;

    // Index directly into this planet's slice of the global biome buffer
    uint count = min(fragBiomeCount, 50u); // Max per-planet cap
    for (uint i = 0u; i < count; i++) {
        BiomeData biome = globalBiomes[fragBiomeOffset + i];

        // Crush temperature from [-150, 150] into [0, 1] to match texture space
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

    vec3 up = normalize(fragNormal);
    vec3 posDx = dFdx(fragPlanetPos);
    vec3 posDy = dFdy(fragPlanetPos);

    Projection proj;
    proj.p = fragPlanetPos / TILE_METERS;
    proj.dpdx = posDx / TILE_METERS;
    proj.dpdy = posDy / TILE_METERS;
    proj.far = smoothstep(0.15, 0.6, max(length(proj.dpdx), length(proj.dpdy)));
    vec3 weights = pow(abs(up), vec3(8.0));
    weights /= weights.x + weights.y + weights.z;
    weights = max(weights - 0.02, 0.0); // skip planes that barely contribute
    proj.weights = weights / (weights.x + weights.y + weights.z);

    BiomeData a = globalBiomes[fragBiomeOffset + nearest];
    Ground ground = sampleGround(a.groundLayer, a.color.rgb, a.colorB.rgb, a.colorC.rgb, proj);

    float border = 0.5 - (secondDistance - nearestDistance) / 0.04; // 0.5 on the border itself
    if (count > 1u && border > 0.0) {
        BiomeData b = globalBiomes[fragBiomeOffset + second];
        ground = heightBlend(ground, sampleGround(b.groundLayer, b.color.rgb, b.colorB.rgb, b.colorC.rgb, proj), border);
    }

    // Bare rock on steep ground, from the slope of the drawn triangle.
    vec3 face = cross(posDx, posDy);
    float flatness = dot(face, face) > 0.0 ? abs(dot(normalize(face), up)) : 1.0;
    float steep = smoothstep(0.12, 0.3, 1.0 - flatness);
    if (steep > 0.0) {
        ground = heightBlend(ground, sampleGround(ROCK_LAYER, ROCK_COLOR, ROCK_COLOR_B, ROCK_COLOR_C, proj), steep);
    }

    outAlbedo = vec4(ground.albedo, 1.0);
    outNormal = vec4(normalize(up + ground.normalDelta) * 0.5 + 0.5, 0.0);
    outMaterial = vec4(ground.roughness, 0.5, 0.0, 0.0);
}
