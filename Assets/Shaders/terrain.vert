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
layout(location = 13) out vec2 fragMacro; // per-vertex low-frequency macroMid (45 m) & macroFar (285 m) breakup

vec3 Turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

float vHash31(vec3 p) {
    p = fract(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return fract((p.x + p.y) * p.z);
}

float vNoise3(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float n000 = vHash31(i + vec3(0,0,0)), n100 = vHash31(i + vec3(1,0,0));
    float n010 = vHash31(i + vec3(0,1,0)), n110 = vHash31(i + vec3(1,1,0));
    float n001 = vHash31(i + vec3(0,0,1)), n101 = vHash31(i + vec3(1,0,1));
    float n011 = vHash31(i + vec3(0,1,1)), n111 = vHash31(i + vec3(1,1,1));
    return mix(
        mix(mix(n000, n100, f.x), mix(n010, n110, f.x), f.y),
        mix(mix(n001, n101, f.x), mix(n011, n111, f.x), f.y),
        f.z);
}

float vFbm2(vec3 p) {
    return vNoise3(p) * 0.6667 + vNoise3(p * 2.07 + vec3(13.1, 7.7, 19.3)) * 0.3333;
}

void main() {
    TerrainInstanceData patch_ = terrainInstances.instances[gl_InstanceIndex];
    fragNormal = inNormal;
    fragClimate = inClimate;
    vec3 texPos = patch_.texture.xyz + inPosition;
    fragTexturePos = texPos;
    fragUp = patch_.up;
    fragTurn = patch_.turn;
    fragBiomeOffset = patch_.biomeBufferOffset;
    fragBiomeCount = patch_.biomeCount;
    fragSeaLevel = patch_.middle.w;
    fragSeaDrawn = patch_.texture.w;
    vec3 relPos = patch_.middle.xyz + Turn(patch_.turn, inPosition);
    fragRelPos = relPos;
    vec3 planetPos = patch_.up * max(patch_.planetRadius, 10.0) + inPosition;
    fragPlanetPos = planetPos;
    fragInteractInfo = uvec2(patch_.interactionTilesPerSide, patch_.planetSeedHash);
    fragRelief = max(patch_.planetRelief, 1.0);

    // Evaluate 45 m & 285 m low-frequency 3D macro noise per-vertex instead of per-pixel (eliminates 32 3D hashes/px!)
    float vDist = length(relPos);
    float orb = smoothstep(350.0, 2400.0, vDist);
    vec3 sDir = normalize(planetPos);
    float mMid, mFar;
    if (orb <= 0.005) {
        mMid = vFbm2(texPos * 0.022);
        mFar = vFbm2(texPos * 0.0035 + vec3(41.7, 17.3, 9.1));
    } else if (orb >= 0.995) {
        mMid = vFbm2(sDir * 48.0 + vec3(7.3, 19.1, 3.7));
        mFar = vFbm2(sDir * 15.0 + vec3(2.1, 5.4, 11.8));
    } else {
        mMid = mix(vFbm2(texPos * 0.022), vFbm2(sDir * 48.0 + vec3(7.3, 19.1, 3.7)), orb);
        mFar = mix(vFbm2(texPos * 0.0035 + vec3(41.7, 17.3, 9.1)), vFbm2(sDir * 15.0 + vec3(2.1, 5.4, 11.8)), orb);
    }
    fragMacro = vec2(mMid, mFar);
    gl_Position = pc.viewProj * vec4(relPos, 1.0);
}
