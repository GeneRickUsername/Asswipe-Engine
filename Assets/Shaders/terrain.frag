#version 450

layout(location = 0) in vec3 fragNormal;
layout(location = 1) in vec2 fragUV;
layout(location = 2) in float fragHeightSample;

// G-Buffer 3-attachment outputs matching your shader prototype configuration
layout(location = 0) out vec4 outAlbedo;
layout(location = 1) out vec4 outNormal;
layout(location = 2) out vec4 outMaterial;

void main() {
    // Procedural height-based biome coloring
    vec3 color;
    if (fragHeightSample < 0.35) {
        // Deep water / beaches
        color = mix(vec3(0.04, 0.15, 0.4), vec3(0.85, 0.78, 0.6), fragHeightSample / 0.35);
    } else if (fragHeightSample < 0.65) {
        // Lowlands / Grass / Forests
        color = mix(vec3(0.12, 0.38, 0.15), vec3(0.25, 0.55, 0.2), (fragHeightSample - 0.35) / 0.3);
    } else if (fragHeightSample < 0.85) {
        // Rocky Mountains
        color = mix(vec3(0.35, 0.35, 0.35), vec3(0.5, 0.5, 0.5), (fragHeightSample - 0.65) / 0.2);
    } else {
        // Snow / Mountain Peaks
        color = mix(vec3(0.5, 0.5, 0.5), vec3(0.95, 0.95, 0.95), (fragHeightSample - 0.85) / 0.15);
    }

    outAlbedo = vec4(color, 1.0);
    outNormal = vec4(normalize(fragNormal) * 0.5 + 0.5, 1.0); // Pack normal to [0,1]
    outMaterial = vec4(0.0, 0.1, 0.0, 1.0); // Metallic = 0.0, Roughness = 0.1
}