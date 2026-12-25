// Water around the camera and on its lens (LensWater.cs).
#include "water.glsl"

float DropHash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }

// How thick the water on the lens is. p counts drops from the top left, down is +y.
float Thick(vec2 p, float wet, float since) {
    float thick = 0.0;
    // Right after it comes out a sheet runs off.
    float sheet = 1.0 - smoothstep(0.0, 0.9, since);
    if (sheet > 0.0) thick += sheet * (0.5 + 0.5 * sin(p.x * 1.7 + 2.0 * sin(p.y * 0.35 - since * 9.0)) * sin(p.y * 0.6 - since * 14.0 + p.x * 0.4));
    // Drops that hold on, and shrink as they dry.
    vec2 cell = floor(p * 1.6), f = fract(p * 1.6) - 0.5;
    float chance = DropHash(cell);
    vec2 middle = (vec2(DropHash(cell + 17.3), DropHash(cell + 41.9)) - 0.5) * 0.6;
    float size = 0.26 * smoothstep(1.0 - wet * 0.55, 1.0, chance);
    if (size > 0.0) thick += 0.6 * smoothstep(size, 0.0, length(f - middle));
    // Drops that run down, each in a lane of its own, and leave a trail.
    float lane = floor(p.x * 0.8), side = fract(p.x * 0.8) - 0.5, own = DropHash(vec2(lane, 3.7));
    float slide = p.y / 7.0 - since * (0.12 + 0.2 * own) - 0.05 * sin(since * 2.3 + own * 40.0) + own * 9.0, turn = floor(slide), along = fract(slide);
    if (DropHash(vec2(lane, turn)) < wet * 0.8) {
        side -= 0.15 * sin(p.y * 0.9 + own * 20.0);
        // It is at 0.85 of its stretch, and what is above it is behind it.
        float below = (along - 0.85) * 7.0 / 1.25;
        thick += smoothstep(0.22, 0.0, length(vec2(side, below > 0.0 ? below : below * 0.6)));
        if (below < 0.0) thick += 0.3 * smoothstep(0.1, 0.0, abs(side)) * smoothstep(0.0, 0.8, along) * wet;
    }
    return thick;
}

// Where the light of a pixel comes from through the drops, from the pixel (share of the picture).
vec2 ThroughDrops(vec2 uv, vec2 size) {
    float wet = u_View.absorbs.w;
    vec2 p = uv * vec2(size.x / size.y, 1.0) * u_View.drops.z;
    const float E = 0.03;
    float here = Thick(p, wet, u_View.drops.x);
    vec2 slope = vec2(Thick(p + vec2(E, 0.0), wet, u_View.drops.x), Thick(p + vec2(0.0, E), wet, u_View.drops.x)) - here;
    // Drops turn the picture over, as a lens does.
    return clamp(slope / E, -4.0, 4.0) * 0.25 * u_View.drops.y * min(wet * 4.0, 1.0) * vec2(size.y / size.x, 1.0);
}

// What the water between the camera and what is seen leaves of its light. The water's edge goes across the lens, which is a little in front of the camera.
vec3 ThroughWater(vec3 light, vec2 uv, float depth) {
    const float LENS = 0.2;
    vec3 way = ViewPlace(uv, max(depth, 1e-6)) - u_View.camera.xyz;
    float far = length(way);
    way /= max(far, 1e-4);
    float up = dot(way, u_View.up.xyz);
    if (u_View.up.w + up * LENS >= 0.0) return light;
    return WaterBetween(light, u_View.absorbs.rgb, vec4(u_View.murk.rgb * u_View.camera.w, u_View.murk.w), max(-u_View.up.w, 0.0), -up, far);
}
