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
    vec2 climate;
    vec3 color;
};

const int NUM_BIOMES = 10;
const Biome biomes[NUM_BIOMES] = Biome[](
    Biome(vec2(0.15, 0.05), vec3(0.92, 0.94, 0.96)),
    Biome(vec2(0.25, 0.25), vec3(0.55, 0.65, 0.70)),
    Biome(vec2(0.45, 0.40), vec3(0.22, 0.42, 0.32)),
    Biome(vec2(0.30, 0.60), vec3(0.68, 0.62, 0.45)),
    Biome(vec2(0.50, 0.60), vec3(0.30, 0.58, 0.25)),
    Biome(vec2(0.75, 0.55), vec3(0.12, 0.45, 0.22)),
    Biome(vec2(0.40, 0.75), vec3(0.58, 0.55, 0.35)),
    Biome(vec2(0.05, 0.85), vec3(0.90, 0.82, 0.58)),
    Biome(vec2(0.50, 0.85), vec3(0.70, 0.68, 0.38)),
    Biome(vec2(0.95, 0.90), vec3(0.05, 0.32, 0.12))
);

void main() {
    float seaLevel = 0.35;

    if (fragHeightSample < seaLevel) {
        vec3 waterColor = mix(vec3(0.04, 0.15, 0.4), vec3(0.10, 0.40, 0.7), fragHeightSample / seaLevel);
        outAlbedo = vec4(waterColor, 1.0);
        outNormal = vec4(normalize(fragNormal) * 0.5 + 0.5, 1.0);
        outMaterial = vec4(0.0, 0.05, 0.0, 1.0);
        return;
    }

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

    if (fragHeightSample > 0.82) {
        float snowBlend = clamp((fragHeightSample - 0.82) / 0.18, 0.0, 1.0);
        bestColor = mix(bestColor, vec3(0.95, 0.95, 0.95), snowBlend);
    }

    outAlbedo = vec4(bestColor, 1.0);
    outNormal = vec4(normalize(fragNormal) * 0.5 + 0.5, 1.0);
    outMaterial = vec4(0.0, 0.1, 0.0, 1.0);
}