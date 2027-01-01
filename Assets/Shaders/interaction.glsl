// Shared CubeSphere Spatial-Hash Surface Interaction Field lookup.
// Declare INTERACTION_HASH_BINDING and INTERACTION_ATLAS_BINDING (and optionally INTERACTION_SET, default 0) before including.
// Channels of the 1024x1024 RGBA16F atlas (16x16 grid of 64x64 tiles):
//   R, G = horizontal push / grass bend / wake velocity in CubeSphere tile (u, v) tangent space (-1..+1)
//   B    = permanent ground depression depth (0..1) for sand, snow, soil, mud footprints & wheel ruts
//   A    = elastic foliage crush & wave disturbance (0..1, springs back slowly)

#ifndef INTERACTION_SET
#define INTERACTION_SET 0
#endif

const uint INTERACTION_HASH_CAP   = 1024u;
const uint INTERACTION_HASH_MASK  = 1023u;
const uint INTERACTION_ATLAS_GRID = 16u;
const float INTERACTION_TILE_PX   = 64.0;
const float INTERACTION_ATLAS_PX  = 1024.0;
const uint INTERACTION_EMPTY_KEY  = 0xFFFFFFFFu;

layout(std430, set = INTERACTION_SET, binding = INTERACTION_HASH_BINDING) readonly buffer InteractionHashTable {
    uvec4 entries[INTERACTION_HASH_CAP]; // x = packedKey, y = planetSeedHash, z = tileSlot (0..255), w = flags
} u_InteractionHash;

layout(set = INTERACTION_SET, binding = INTERACTION_ATLAS_BINDING) uniform sampler2D u_InteractionAtlas;

// Exact GLSL counterpart of Asswipe.Shared.Data.Ground.CubeSphere.Place(dir).
void interactionCubePlace(vec3 dir, out uint side, out vec2 uv) {
    vec3 a = abs(dir);
    vec3 outward, right, up;
    if (a.x >= a.y && a.x >= a.z) {
        if (dir.x >= 0.0) { side = 0u; outward = vec3( 1, 0, 0); right = vec3( 0, 0,-1); up = vec3(0, 1, 0); }
        else              { side = 1u; outward = vec3(-1, 0, 0); right = vec3( 0, 0, 1); up = vec3(0, 1, 0); }
    } else if (a.y >= a.z) {
        if (dir.y >= 0.0) { side = 2u; outward = vec3( 0, 1, 0); right = vec3( 1, 0, 0); up = vec3(0, 0,-1); }
        else              { side = 3u; outward = vec3( 0,-1, 0); right = vec3( 1, 0, 0); up = vec3(0, 0, 1); }
    } else {
        if (dir.z >= 0.0) { side = 4u; outward = vec3( 0, 0, 1); right = vec3( 1, 0, 0); up = vec3(0, 1, 0); }
        else              { side = 5u; outward = vec3( 0, 0,-1); right = vec3(-1, 0, 0); up = vec3(0, 1, 0); }
    }
    float depth = max(dot(dir, outward), 1e-6);
    const float k = 1.2732395447; // 4 / PI
    uv = vec2(atan(dot(dir, right) / depth) * k, atan(dot(dir, up) / depth) * k);
}

void interactionCubeTangents(uint side, out vec3 right, out vec3 up) {
    if      (side == 0u) { right = vec3( 0, 0,-1); up = vec3(0, 1, 0); }
    else if (side == 1u) { right = vec3( 0, 0, 1); up = vec3(0, 1, 0); }
    else if (side == 2u) { right = vec3( 1, 0, 0); up = vec3(0, 0,-1); }
    else if (side == 3u) { right = vec3( 1, 0, 0); up = vec3(0, 0, 1); }
    else if (side == 4u) { right = vec3( 1, 0, 0); up = vec3(0, 1, 0); }
    else                 { right = vec3(-1, 0, 0); up = vec3(0, 1, 0); }
}

uint interactionPackKeyLo(uint side, uint tx) {
    return ((side & 7u) << 28u) | (tx & 0x0FFFFFFFu);
}

uint interactionPackKeyHi(uint ty) {
    return ty & 0x0FFFFFFFu;
}

uint interactionHash(uint keyLo, uint keyHi, uint planetHash) {
    uint h = (keyLo ^ (keyHi * 0x85EBCA6Bu)) ^ (planetHash * 0x9E3779B9u);
    h ^= h >> 16u;
    h *= 0x7FEB352Du;
    h ^= h >> 15u;
    h *= 0x846CA68Bu;
    h ^= h >> 16u;
    return h & INTERACTION_HASH_MASK;
}

int interactionFindSlot(uint side, uint tx, uint ty, uint planetHash) {
    uint keyLo = interactionPackKeyLo(side, tx);
    uint keyHi = interactionPackKeyHi(ty);
    uint idx = interactionHash(keyLo, keyHi, planetHash);
    for (uint probe = 0u; probe < 12u; probe++) {
        uvec4 e = u_InteractionHash.entries[(idx + probe) & INTERACTION_HASH_MASK];
        if (e.x == INTERACTION_EMPTY_KEY) return -1;
        if (e.x == keyLo && e.w == keyHi && e.y == planetHash) return int(e.z);
    }
    return -1;
}

vec2 interactionSlotUv(int slot, vec2 localUv) {
    uint sx = uint(slot) % INTERACTION_ATLAS_GRID;
    uint sy = uint(slot) / INTERACTION_ATLAS_GRID;
    // Inset by 1 texel inside each 64x64 slot so hardware bilinear filtering never bleeds across neighboring tiles
    vec2 inset = (localUv * (INTERACTION_TILE_PX - 2.0) + 1.0) / INTERACTION_ATLAS_PX;
    return (vec2(float(sx), float(sy)) * INTERACTION_TILE_PX) / INTERACTION_ATLAS_PX + inset;
}

// Samples the unified 4-channel interaction field at a unit planet-local direction.
vec4 sampleInteractionField(vec3 planetDir, uint tilesPerSide, uint planetHash, out uint outSide) {
    outSide = 0u;
    if (tilesPerSide == 0u) return vec4(0.0);
    vec2 cuv;
    interactionCubePlace(planetDir, outSide, cuv);
    vec2 scaled = clamp((cuv * 0.5 + 0.5) * float(tilesPerSide), vec2(0.0), vec2(float(tilesPerSide) - 0.0001));
    uvec2 tile = uvec2(floor(scaled));
    int slot = interactionFindSlot(outSide, tile.x, tile.y, planetHash);
    if (slot < 0) return vec4(0.0);
    vec2 localUv = fract(scaled);
    return textureLod(u_InteractionAtlas, interactionSlotUv(slot, localUv), 0.0);
}

// Samples permanent ground depression (B) + local tile-space gradient for recessed 3D footprints/tire ruts in terrain.frag.
bool sampleInteractionFootprint(vec3 planetDir, uint tilesPerSide, uint planetHash, out float depression, out vec2 gradUV, out uint outSide) {
    depression = 0.0;
    gradUV = vec2(0.0);
    outSide = 0u;
    if (tilesPerSide == 0u) return false;
    vec2 cuv;
    interactionCubePlace(planetDir, outSide, cuv);
    vec2 scaled = clamp((cuv * 0.5 + 0.5) * float(tilesPerSide), vec2(0.0), vec2(float(tilesPerSide) - 0.0001));
    uvec2 tile = uvec2(floor(scaled));
    int slot = interactionFindSlot(outSide, tile.x, tile.y, planetHash);
    if (slot < 0) return false;

    vec2 localUv = fract(scaled);
    vec2 centerAtlas = interactionSlotUv(slot, localUv);
    float eps = 1.0 / INTERACTION_ATLAS_PX;

    depression = textureLod(u_InteractionAtlas, centerAtlas, 0.0).b;
    float bx0 = textureLod(u_InteractionAtlas, interactionSlotUv(slot, clamp(localUv - vec2(1.0 / 62.0, 0.0), 0.0, 1.0)), 0.0).b;
    float bx1 = textureLod(u_InteractionAtlas, interactionSlotUv(slot, clamp(localUv + vec2(1.0 / 62.0, 0.0), 0.0, 1.0)), 0.0).b;
    float by0 = textureLod(u_InteractionAtlas, interactionSlotUv(slot, clamp(localUv - vec2(0.0, 1.0 / 62.0), 0.0, 1.0)), 0.0).b;
    float by1 = textureLod(u_InteractionAtlas, interactionSlotUv(slot, clamp(localUv + vec2(0.0, 1.0 / 62.0), 0.0, 1.0)), 0.0).b;
    // Bounded slope derivative matching natural ~30 deg angle of repose for both recessed bowls (B>0) & raised lips (B<0)
    gradUV = clamp(vec2(bx1 - bx0, by1 - by0) * 1.4, vec2(-1.2), vec2(1.2));
    return abs(depression) > 0.003 || dot(gradUV, gradUV) > 1e-5;
}

// Debug helper for F9 on-ground visualization: returns raw 4-channel interaction sample, tile local UV, and whether tile is allocated.
void sampleInteractionDebug(vec3 planetDir, uint tilesPerSide, uint planetHash, out vec4 field, out vec2 localUv, out bool hasTile) {
    field = vec4(0.0);
    localUv = vec2(0.0);
    hasTile = false;
    if (tilesPerSide == 0u) return;
    uint side;
    vec2 cuv;
    interactionCubePlace(planetDir, side, cuv);
    vec2 scaled = clamp((cuv * 0.5 + 0.5) * float(tilesPerSide), vec2(0.0), vec2(float(tilesPerSide) - 0.0001));
    uvec2 tile = uvec2(floor(scaled));
    localUv = fract(scaled);
    int slot = interactionFindSlot(side, tile.x, tile.y, planetHash);
    if (slot < 0) return;
    hasTile = true;
    field = textureLod(u_InteractionAtlas, interactionSlotUv(slot, localUv), 0.0);
}
