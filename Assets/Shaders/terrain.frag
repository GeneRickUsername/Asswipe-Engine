#version 450

layout(location = 0) in vec3 fragNormal;
layout(location = 1) in vec2 fragUV;
layout(location = 2) in float fragHeightSample;
layout(location = 3) in float fragPrecipitation;
layout(location = 4) in float fragTemperature;
layout(location = 5) in vec2 fragGlobalUV;
layout(location = 6) flat in uint fragBiomeOffset;
layout(location = 7) flat in uint fragBiomeCount;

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

void main() {
    vec4 pixelClimate = texture(heightmapTexture, fragGlobalUV);
    float height = pixelClimate.r;
    float precipitation = pixelClimate.g;
    float temperature = pixelClimate.b;

    float seaLevel = 0.35;
    if (height < seaLevel) {
        vec3 waterColor = mix(vec3(0.04, 0.15, 0.4), vec3(0.10, 0.40, 0.7), height / seaLevel);
        outAlbedo = vec4(waterColor, 1.0);
        outNormal = vec4(normalize(fragNormal) * 0.5 + 0.5, 1.0);
        outMaterial = vec4(0.0, 0.05, 0.0, 1.0);
        return;
    }

    vec2 climateCoords = vec2(precipitation, temperature);
    vec3 bestColor = vec3(0.5);
    float minDistance = 1e10;

    // Index directly into this planet's slice of the global biome buffer
    uint count = min(fragBiomeCount, 50u); // Max per-planet cap
    for (uint i = 0u; i < count; i++) {
        BiomeData biome = globalBiomes[fragBiomeOffset + i];
        vec2 biomeClimate = vec2(biome.precipitation, biome.temperature);
        
        float dist = distance(climateCoords, biomeClimate);
        if (dist < minDistance) {
            minDistance = dist;
            bestColor = biome.color.rgb;
        }
    }

    if (height > 0.82) {
        float snowBlend = clamp((height - 0.82) / 0.18, 0.0, 1.0);
        bestColor = mix(bestColor, vec3(0.95, 0.95, 0.95), snowBlend);
    }

    outAlbedo = vec4(bestColor, 1.0);
    outNormal = vec4(normalize(fragNormal) * 0.5 + 0.5, 1.0);
    outMaterial = vec4(0.0, 0.1, 0.0, 1.0);
}