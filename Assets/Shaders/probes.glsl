// The bounced light that is remembered (BounceLightPass.cs): chunks of 4 x 4 x 4 probes that belong to a place in a space, at a
// level that says how far apart the probes are. A probe holds the light there as L1 spherical harmonics and, in the w of the four, how
// much of the sky it sees the same way. A table for every space in sight says where the chunks near the camera are.
// Declare PROBE_LIGHT, PROBE_TABLE, PROBE_PLACES and PROBE_TRUST (set 0 bindings) before this, and PROBE_ACCESS when it is not only read.
#ifndef PROBE_ACCESS
#define PROBE_ACCESS readonly
#endif

// As in ProbeTable.cs and ProbeChunk.cs.
// The first PROBE_SIGHTS frames are of spaces the camera sees into, the others of what is seen through a wormhole.
const int PROBE_SIGHTS = 4, PROBE_FRAMES = 6, PROBE_LEVELS = 5, PROBE_WINDOW = 32, PROBE_SIDE = 4;
const float PROBE_BURIED = -1.0; // in the first w: inside something solid

struct ProbeFrame {
    vec4 turn;     // from the camera's space into this one
    vec4 offset;   // xyz, w = 1 when only what is in the box belongs to it
    vec4 back;     // and the other way
    vec4 backOffset;
    vec4 low, high; // the box, in this space
    vec4 eye;      // xyz the camera in this space, or where it is seen from
    vec4 sky;      // rgb the radiance of its sky, w up to where its probes are 1 m apart
    ivec4 base[PROBE_LEVELS]; // the first chunk of each window
};
layout(std430, set = 0, binding = PROBE_LIGHT) PROBE_ACCESS buffer ProbeLightBuffer { vec4 u_Probes[]; };
layout(std430, set = 0, binding = PROBE_TABLE) readonly buffer ProbeTableBuffer { uint u_ProbeTable[]; };
layout(std430, set = 0, binding = PROBE_PLACES) readonly buffer ProbePlaces {
    vec4 skyLight; // rgb the sky's radiance, a = 1 when open ground is lit by it
    vec4 look;     // x up to where probes are 1 m apart, y how many frames the camera sees into (0: off), z which set of mouths is this frame's (mouths.glsl)
    // The sea of the planet the camera is at (sea_light.glsl).
    vec4 seaFrom;  // xyz the camera, w the radius of the sea (m), 0: there is none
    vec4 seaUp;    // xyz away from the planet's middle there, w how high the camera is over the still water (m)
    vec4 seaTakes; // rgb the share of each colour a metre takes, w how much murk a metre adds
    vec4 seaMurk;  // rgb the light of the murk right under the surface
    ProbeFrame frames[PROBE_FRAMES];
} u_ProbePlaces;
layout(std430, set = 0, binding = PROBE_TRUST) PROBE_ACCESS buffer ProbeTrust { float u_ProbeTrust[]; }; // how far a chunk is shown yet

// What of the irradiance a convolved L1 function gives on a surface.
const vec4 PROBE_COSINE = vec4(0.886227, 1.023328, 1.023328, 1.023328);

vec3 ProbeTurn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

// The space a point belongs to: the first ship whose box holds it, else the last frame. -1: none.
int ProbeFrameOf(vec3 p, out vec3 there) {
    int count = int(u_ProbePlaces.look.y);
    for (int i = 0; i < count; i++) {
        vec4 fTurn = u_ProbePlaces.frames[i].turn;
        vec4 fOff = u_ProbePlaces.frames[i].offset;
        vec3 fLow = u_ProbePlaces.frames[i].low.xyz;
        vec3 fHigh = u_ProbePlaces.frames[i].high.xyz;
        there = ProbeTurn(fTurn, p) + fOff.xyz;
        if (fOff.w < 0.5 || all(greaterThan(there, fLow)) && all(lessThan(there, fHigh))) return i;
    }
    return -1;
}

// The number of a chunk's entry in the table, or -1 when it is out of the window.
int ProbeEntry(int frame, int level, ivec3 chunk) {
    ivec3 off = chunk - u_ProbePlaces.frames[frame].base[level].xyz;
    if (any(lessThan(off, ivec3(0))) || any(greaterThanEqual(off, ivec3(PROBE_WINDOW)))) return -1;
    ivec3 at = chunk & (PROBE_WINDOW - 1);
    return (((frame * PROBE_LEVELS + level) * PROBE_WINDOW + at.z) * PROBE_WINDOW + at.y) * PROBE_WINDOW + at.x;
}

// Which level is meant for a point (as a fraction: the way to the next one).
float ProbeLevel(int frame, vec3 there) {
    return clamp(log2(max(distance(there, u_ProbePlaces.frames[frame].eye.xyz) / u_ProbePlaces.frames[frame].sky.w, 1.0)), 0.0, float(PROBE_LEVELS - 1));
}
float ProbeBlend(float level) { return smoothstep(0.7, 1.0, fract(level)); }

// Off the wall a little, so that the probes behind it count for less.
vec3 ProbeFrom(vec3 there, vec3 n, int level) { return (there + n * float(1 << level) * 0.5) / float(1 << level) - 0.5; }

vec3 ProbeIrradiance(uint probe, vec3 n, vec3 sky) {
    vec4 basis = PROBE_COSINE * vec4(1.0, n);
    vec4 light = u_Probes[probe] * basis.x + u_Probes[probe + 1u] * basis.y + u_Probes[probe + 2u] * basis.z + u_Probes[probe + 3u] * basis.w;
    return max(light.rgb, vec3(0.0)) + max(light.w, 0.0) * sky;
}

// The irradiance on a surface from one level. Returns how much is known of it (0: nothing).
float ProbeSample(int frame, int level, vec3 there, vec3 n, out vec3 irradiance) {
    irradiance = vec3(0.0);
    float spacing = float(1 << level), total = 0.0, known = 0.0, trust = 0.0;
    vec3 f = ProbeFrom(there, n, level);
    ivec3 base = ivec3(floor(f)), last = ivec3(0x7FFFFFFF);
    vec3 w = f - vec3(base);
    uint slot = 0u;
    for (int i = 0; i < 8; i++) {
        ivec3 o = ivec3(i & 1, (i >> 1) & 1, i >> 2), cell = base + o, chunk = cell >> 2;
        if (chunk != last) {
            int entry = ProbeEntry(frame, level, chunk);
            uint tableVal = u_ProbeTable[uint(max(entry, 0))];
            slot = entry < 0 ? 0u : tableVal;
            float trustVal = u_ProbeTrust[max(slot, 1u) - 1u];
            trust = slot == 0u ? 0.0 : trustVal;
            last = chunk;
        }
        if (slot == 0u) continue;
        vec3 ww = mix(1.0 - w, w, vec3(o));
        float share = ww.x * ww.y * ww.z;
        // Skip near-zero trilinear corners (< 2% weight): cuts scattered 64-byte SSBO probe reads nearly in half!
        if (share < 0.02) continue;
        known += share * trust;
        ivec3 at = cell & (PROBE_SIDE - 1);
        uint probe = ((slot - 1u) * uint(PROBE_SIDE * PROBE_SIDE * PROBE_SIDE) + uint((at.z * PROBE_SIDE + at.y) * PROBE_SIDE + at.x)) * 4u;
        if (u_Probes[probe].w < 0.0) continue;
        // Probes behind the surface count for less.
        vec3 toProbe = (vec3(cell) + 0.5) * spacing - there;
        float facing = clamp(dot(normalize(toProbe + n * 1e-3), n) * 0.5 + 0.6, 0.05, 1.0);
        float weight = (share + 1e-4) * facing * trust;
        irradiance += ProbeIrradiance(probe, n, u_ProbePlaces.frames[frame].sky.rgb) * weight;
        total += weight;
    }
    if (total <= 1e-6) return 0.0;
    irradiance /= total;
    return clamp(known, 0.0, 1.0);
}

// The irradiance on a surface, in the coordinates of a frame. Returns how much is known of it. Levels go over into each other with
// the distance, and where one has nothing yet the next coarser one that has something is used, then a finer one.
float ProbeLightIn(int frame, vec3 there, vec3 facing, out vec3 irradiance) {
    irradiance = vec3(0.0);
    vec3 light;
    float level = ProbeLevel(frame, there), rest = 1.0;
    int first = int(level);
    vec3 own = vec3(0.0);
    float ownKnown = ProbeSample(frame, first, there, facing, own);
    float share = ownKnown * (first < PROBE_LEVELS - 1 ? 1.0 - ProbeBlend(level) : 1.0);
    irradiance = own * share;
    rest -= share;
    // Cap cascade fallback to at most 2 coarser levels (or 1 finer if mostly empty) so newly approached indoor rooms
    // always fall back smoothly to ready coarser chunks without cascading across all 5 levels!
#ifndef PROBE_SINGLE_LEVEL
    if (rest > 0.08 && first + 1 < PROBE_LEVELS) {
        float known = ProbeSample(frame, first + 1, there, facing, light) * rest;
        irradiance += light * known;
        rest -= known;
    }
    if (rest > 0.08 && first + 2 < PROBE_LEVELS) {
        float known = ProbeSample(frame, first + 2, there, facing, light) * rest;
        irradiance += light * known;
        rest -= known;
    }
    if (rest > 0.5 && first - 1 >= 0) {
        float known = ProbeSample(frame, first - 1, there, facing, light) * rest;
        irradiance += light * known;
        rest -= known;
    }
#endif
    float found = 1.0 - rest;
    if (found <= 0.0) return 0.0;
    irradiance /= found;
    return found;
}

// The same for a surface in the camera's space.
float ProbeLight(vec3 p, vec3 n, out vec3 irradiance) {
    irradiance = vec3(0.0);
    vec3 there;
    int frame = ProbeFrameOf(p, there);
    return frame < 0 ? 0.0 : ProbeLightIn(frame, there, ProbeTurn(u_ProbePlaces.frames[frame].turn, n), irradiance);
}

// The same for a surface on some side of a wormhole. `side`: 0 one nothing is known of, 1 the camera's, 2 and up those that are seen through it.
float ProbeLightOn(int side, vec3 p, vec3 n, out vec3 irradiance) {
    irradiance = vec3(0.0);
    float frameCount = u_ProbePlaces.look.y;
    if (side < 1 || frameCount < 0.5) return 0.0;
    return side == 1 ? ProbeLight(p, n, irradiance) : ProbeLightIn(clamp(PROBE_SIGHTS + side - 2, 0, PROBE_FRAMES - 1), p, n, irradiance);
}

// A chunk that a surface needs, in the coordinates of a frame: one of those round it, picked by three random numbers. -1: none.
int ProbeNeededIn(int frame, vec3 there, vec3 facing, vec3 random) {
    float exact = ProbeLevel(frame, there);
    int level = int(exact);
    // Now and then a coarser one, to fall back on.
    if (random.x < ProbeBlend(exact)) level++;
    if (random.y < 0.12) level += 2;
    level = min(level, PROBE_LEVELS - 1);
    uint corner = uint(random.z * 8.0);
    ivec3 cell = ivec3(floor(ProbeFrom(there, facing, level))) + ivec3(corner & 1u, (corner >> 1) & 1u, (corner >> 2) & 1u);
    return ProbeEntry(frame, level, cell >> 2);
}

// The same for a surface in the camera's space.
int ProbeNeeded(vec3 p, vec3 n, vec3 random) {
    vec3 there;
    int frame = ProbeFrameOf(p, there);
    return frame < 0 ? -1 : ProbeNeededIn(frame, there, ProbeTurn(u_ProbePlaces.frames[frame].turn, n), random);
}
