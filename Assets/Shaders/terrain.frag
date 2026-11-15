#version 450

layout(location = 0) in vec3 fragNormal;
layout(location = 1) in vec2 fragUV;
layout(location = 2) in float fragHeightSample;
layout(location = 3) in float fragPrecipitation;
layout(location = 4) in float fragTemperature;

layout(location = 0) out vec4 outAlbedo;
layout(location = 1) out vec4 outNormal;
layout(location = 2) out vec4 outMaterial;

struct Biome {
    vec2 climate; // x = precipitation, y = temperature
    vec3 color;
};

// Whittaker-style biome definitions in [0, 1] climate space
const int NUM_BIOMES = 8;
const Biome biomes[NUM_BIOMES] = Biome[](
    Biome(vec2(0.1, 0.1), vec3(0.90, 0.92, 0.95)), // Polar / Ice Cap
    Biome(vec2(0.2, 0.3), vec3(0.55, 0.65, 0.70)), // Tundra
    Biome(vec2(0.3, 0.6), vec3(0.25, 0.45, 0.30)), // Boreal Forest / Taiga
    Biome(vec2(0.1, 0.9), vec3(0.92, 0.85, 0.60)), // Desert / Arid
    Biome(vec2(0.5, 0.9), vec3(0.75, 0.70, 0.40)), // Savanna / Grassland
    Biome(vec2(0.6, 0.6), vec3(0.15, 0.50, 0.20)), // Temperate Grassland / Forest
    Biome(vec2(0.85, 0.7), vec3(0.08, 0.40, 0.25)), // Temperate Rainforest
    Biome(vec2(0.9, 0.95), vec3(0.05, 0.30, 0.10))  // Tropical Rainforest
);

void main() {
    float seaLevel = 0.35; // Adjust to match your waterLevelRatio

    // 1. Handle Ocean / Water rendering
    if (fragHeightSample < seaLevel) {
        vec3 waterColor = mix(vec3(0.04, 0.15, 0.4), vec3(0.10, 0.40, 0.7), fragHeightSample / seaLevel);
        outAlbedo = vec4(waterColor, 1.0);
        outNormal = vec4(normalize(fragNormal) * 0.5 + 0.5, 1.0);
        outMaterial = vec4(0.0, 0.05, 0.0, 1.0); // Smooth water surface
        return;
    }

    // 2. Voronoi Biome Pick based on Precipitation & Temperature
    vec2 pixelClimate = vec2(fragPrecipitation, fragTemperature);
    
    vec3 bestColor = biomes[0].color;
    float minDistance = 1e10;

    for (int i = 0; i < NUM_BIOMES; i++) {
        float dist = distance(pixelClimate, biomes[i].climate);
        if (dist < minDistance) {
            minDistance = dist;
            bestColor = biomes[i].color;
        }
    }

    // 3. High-altitude mountain peak / snow overlay override
    if (fragHeightSample > 0.82) {
        float snowBlend = clamp((fragHeightSample - 0.82) / 0.18, 0.0, 1.0);
        bestColor = mix(bestColor, vec3(0.95, 0.95, 0.95), snowBlend);
    }

    outAlbedo = vec4(bestColor, 1.0);
    outNormal = vec4(normalize(fragNormal) * 0.5 + 0.5, 1.0);
    outMaterial = vec4(0.0, 0.1, 0.0, 1.0); // Standard terrain roughness
}