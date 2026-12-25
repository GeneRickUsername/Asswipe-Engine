#version 450

// The surface of the sea, into the g-buffer: the reflections and the lamps' glints come from there like those of anything shiny.
#include "ocean.glsl"

layout(location = 0) in vec3 v_Offset;
layout(location = 1) in vec3 v_Up;
layout(location = 2) in vec3 v_FromEye;
layout(location = 3) flat in uint v_Sea;

layout(location = 0) out vec4 outAlbedo;
layout(location = 1) out vec4 outNormal;
layout(location = 2) out vec4 outMaterial;

const float WATER = 14.0 / 255.0;         // SurfaceLighting.yml
const vec3 FOAM = vec3(0.85);
const float SHORE = 0.4, SHORE_FOAM = 0.5; // how deep the foam at the shore goes (m), and how thick it is
const float LEVELS = 6.0;                 // mips after which hardly any slope is left

const float DRIFTS = 8.0;                 // seconds that a streak goes with the current before it fades (as in GpuSea.cs)
const float STREAKS = 24.0;               // patches of foam across a tile of the second size
const float STREAKS_REACH = 400.0;        // m

float FlowHash(vec2 cell) {
    cell = mod(cell, STREAKS);
    return fract(sin(dot(cell, vec2(127.1, 311.7))) * 43758.5453);
}
// Smooth patches that repeat with the tile.
float FlowNoise(vec2 p) {
    vec2 cell = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(FlowHash(cell), FlowHash(cell + vec2(1.0, 0.0)), f.x), mix(FlowHash(cell + vec2(0.0, 1.0)), FlowHash(cell + vec2(1.0, 1.0)), f.x), f.y);
}

// Foam that a current carries along. Each patch goes with the water for a while and fades, and another takes over, or they would be torn apart.
float Streaks(Sea sea, vec3 n, vec3 weights, float away) {
    vec3 flow = texture(u_Flow, n).xyz, u, v;
    float strength = min(length(flow) * sea.cascade[2].z, 1.0) * (1.0 - smoothstep(STREAKS_REACH * 0.5, STREAKS_REACH, away)), sum = 0.0;
    if (strength < 0.01) return 0.0;
    for (int side = 0; side < 3; side++) {
        if (weights[side] <= 0.0) continue;
        Axes(side, n, u, v);
        vec2 at = InTile(sea, 1, side, v_Offset, u, v) * STREAKS, goes = vec2(dot(flow, u), dot(flow, v)) * DRIFTS / sea.tile[1].w * STREAKS;
        for (int k = 0; k < 2; k++) {
            float age = fract(sea.cascade[1].z / DRIFTS + float(k) * 0.5);
            vec2 p = at - goes * (age - 0.5) + float(k) * 7.0;
            float thick = FlowNoise(p) * 0.65 + FlowNoise(p * 3.0) * 0.35;
            sum += smoothstep(0.55, 0.8, thick) * (1.0 - abs(2.0 * age - 1.0)) * weights[side] * weights[side];
        }
    }
    return sum * strength;
}

void main() {
    Sea sea = seas[v_Sea];
    vec3 n = normalize(v_Up), dx = dFdx(v_Offset), dy = dFdy(v_Offset);
    float depth = texture(u_Depth, n).r, away = length(v_FromEye);
    if (depth < -sea.cascade[0].z) discard; // or cellars would be flooded

    vec3 weights = Sides(n), rise = vec3(0.0), u, v;
    float squeezed = 0.0, lost = 0.0, small = max(min(length(dx), length(dy)), 1e-6);
    float kept[3];
    for (int c = 0; c < 3; c++) {
        kept[c] = Kept(sea, c, depth, away);
        // What is too small or too far to be seen as waves makes the water rougher instead.
        float seen = kept[c] * kept[c] * (1.0 - clamp(log2(small * POINTS / sea.tile[c].w) / LEVELS, 0.0, 1.0));
        lost += sea.cascade[c].y * max(tanh(sea.cascade[c].x * max(depth, 0.0)) - seen, 0.0);
    }
    if (away < sea.look.y) {
        for (int side = 0; side < 3; side++) {
            if (weights[side] <= 0.0) continue;
            Axes(side, n, u, v);
            vec4 wave = vec4(0.0);
            for (int c = 0; c < 3; c++) {
                float wide = sea.tile[c].w;
                wave += textureGrad(u_Slope, vec3(InTile(sea, c, side, v_Offset, u, v), float(c)), vec2(dot(dx, u), dot(dx, v)) / wide, vec2(dot(dy, u), dot(dy, v)) / wide) * kept[c];
            }
            vec2 width = 1.0 + wave.zw * sea.look.x, slope = wave.xy / max(width, 0.2);
            rise += (u * slope.x + v * slope.y) * weights[side];
            squeezed += width.x * width.y * weights[side] * weights[side];
        }
    } else squeezed = 1.0;

    vec3 normal = normalize(n - rise + n * dot(rise, n));
    if (dot(normal, v_FromEye) > 0.0) normal = sea.up.w < 0.0 ? -normal : normalize(normal - v_FromEye * dot(normal, v_FromEye) / (away * away) * 1.02);

    float foam = max(smoothstep(sea.deep.w, sea.shallow.w, squeezed), SHORE_FOAM * (1.0 - smoothstep(0.0, SHORE, abs(depth))) * smoothstep(1.15, 0.85, squeezed));
    foam = max(foam, Streaks(sea, n, weights, away));
    vec3 color = mix(sea.shallow.rgb, sea.deep.rgb, 1.0 - exp(-max(depth, 0.0) / sea.look.w));
    float smooth_ = sea.look.z * sea.look.z, roughness = pow(smooth_ * smooth_ + lost, 0.25);
    bool clear = sea.grid.z == 1u;
    outAlbedo = vec4(mix(clear ? vec3(0.0) : color, FOAM, foam), 1.0);
    outNormal = vec4(Turn(sea.turn, normal) * 0.5 + 0.5, 0.0);
    // The last says that sea.comp adds what is behind it. From below that has what is mirrored, too.
    outMaterial = vec4(clamp(mix(roughness, 0.9, foam), 0.04, 1.0), clear && sea.up.w < 0.0 ? 0.0 : 0.5, WATER, clear ? 1.0 : 0.0);
}
