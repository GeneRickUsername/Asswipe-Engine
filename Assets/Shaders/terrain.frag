#version 450

layout(location = 0) in vec3 fragNormal;
layout(location = 1) in vec2 fragUV;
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
    vec2 _padding;
};

// Global Biome SSBO shared across all planets in the frame
layout(std430, set = 0, binding = 2) readonly buffer GlobalBiomeBuffer {
    BiomeData globalBiomes[];
};

layout(location = 0) out vec4 outAlbedo;
layout(location = 1) out vec4 outNormal;
layout(location = 2) out vec4 outMaterial;


vec2 sphereToEquirectangular(vec3 dir) {
    float u = 0.5 + (atan(dir.z, dir.x) / (2.0 * 3.14159265359));
    float v = 0.5 + (asin(clamp(dir.y, -1.0, 1.0)) / 3.14159265359);
    return vec2(u, v);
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

    vec2 climateCoords = vec2(precipitation, temperature);
    vec3 bestColor = vec3(0.5);
    float minDistance = 1e10;

    // Index directly into this planet's slice of the global biome buffer
    uint count = min(fragBiomeCount, 50u); // Max per-planet cap
    for (uint i = 0u; i < count; i++) {
        BiomeData biome = globalBiomes[fragBiomeOffset + i];

        // Crush temperature from [-150, 150] into [0, 1] to match texture space
        float normalizedTemp = clamp((biome.temperature + 150.0) / 300.0, 0.0, 1.0);
        vec2 biomeClimate = vec2(biome.precipitation, normalizedTemp);

        float dist = distance(climateCoords, biomeClimate);
        if (dist < minDistance) {
            minDistance = dist;
            bestColor = biome.color.rgb;
        }
    }

    outAlbedo = vec4(bestColor, 1.0);
    outNormal = vec4(normalize(fragNormal) * 0.5 + 0.5, 0.0);
    outMaterial = vec4(0.9, 0.5, 0.0, 0.0);
}