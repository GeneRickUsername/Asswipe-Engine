// The live light probes (LiveLightPass.cs, ProbeClipmap.cs): grids nested round the camera, 4 vec4 a probe: the bounced light as L1
// spherical harmonics, with in the w of the first the share of its rays that did not start inside something, and in the w of the others
// the world cell it was traced for. A place in a grid that the camera has moved on holds another cell until it is traced.
const int LIVE_LEVELS = 4;
const ivec3 LIVE_DIMS = ivec3(32, 16, 32);
const int LIVE_PER_LEVEL = 32 * 16 * 32;

struct LiveLevel {
    vec4 origin; // w metres between probes
    ivec4 base;  // xyz the first cell of the grid
};

// Cell g lives at place mod(g, dims). The dims are powers of two, so that is its low bits, of cells below zero too.
ivec3 LiveCell(ivec3 place, ivec3 base) { return base + ((place - base) & (LIVE_DIMS - 1)); }
uint LiveProbe(int level, ivec3 cell) {
    ivec3 p = cell & (LIVE_DIMS - 1);
    return uint(level * LIVE_PER_LEVEL + (p.z * LIVE_DIMS.y + p.y) * LIVE_DIMS.x + p.x);
}
