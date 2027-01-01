#version 450

// The ground of planets. Every patch is made in GroundMesher.cs, with positions from its own middle.
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec3 inClimate; // height as a share of the planet's height range, rain, warmth

struct TerrainInstanceData {
    vec4 middle;  // of the patch, in the world; w: sea level as a share of the height range
    vec4 texture; // the same as the ground textures count: from the planet's middle, less whole kilometres; w: 1 where the sea is drawn (ocean.vert)
    vec4 turn;    // from the planet's axes to the world's
    vec3 up;      // along the planet's axes
    uint biomeBufferOffset;
    uint biomeCount;
    float planetRadius;
    uint interactionTilesPerSide;
    uint planetSeedHash;
    float planetRelief;
    float _pad0;
    float _pad1;
    float _pad2;
};

layout(std430, set = 0, binding = 1) readonly buffer TerrainInstanceBuffer {
    TerrainInstanceData instances[];
} terrainInstances;

layout(push_constant) uniform PushConstants {
    mat4 viewProj;
} pc;

layout(location = 0) out vec3 fragNormal;
layout(location = 1) out vec3 fragClimate;
layout(location = 2) out vec3 fragTexturePos; // metres, for tiling the ground textures
layout(location = 3) flat out vec3 fragUp;
layout(location = 4) flat out uint fragBiomeOffset;
layout(location = 5) flat out uint fragBiomeCount;
layout(location = 6) flat out float fragSeaLevel;
layout(location = 7) flat out vec4 fragTurn;
layout(location = 8) flat out float fragSeaDrawn;
layout(location = 9) out vec3 fragRelPos;
layout(location = 10) out vec3 fragPlanetPos; // exact planet-local position (m) for spatial-hash interaction lookup
layout(location = 11) flat out uvec2 fragInteractInfo; // x = tilesPerSide, y = planetSeedHash
layout(location = 12) flat out float fragRelief; // planet MaxElevationInMeters (m)

vec3 Turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

void main() {
    TerrainInstanceData patch_ = terrainInstances.instances[gl_InstanceIndex];
    fragNormal = inNormal;
    fragClimate = inClimate;
    fragTexturePos = patch_.texture.xyz + inPosition;
    fragUp = patch_.up;
    fragTurn = patch_.turn;
    fragBiomeOffset = patch_.biomeBufferOffset;
    fragBiomeCount = patch_.biomeCount;
    fragSeaLevel = patch_.middle.w;
    fragSeaDrawn = patch_.texture.w;
    vec3 relPos = patch_.middle.xyz + Turn(patch_.turn, inPosition);
    fragRelPos = relPos;
    fragPlanetPos = patch_.up * max(patch_.planetRadius, 10.0) + inPosition;
    fragInteractInfo = uvec2(patch_.interactionTilesPerSide, patch_.planetSeedHash);
    fragRelief = max(patch_.planetRelief, 1.0);
    gl_Position = pc.viewProj * vec4(relPos, 1.0);
}
