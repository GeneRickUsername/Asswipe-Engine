// What the three steps of the reflections share (ReflectionPass.cs).
#define PROBE_LIGHT 3
#define PROBE_TABLE 4
#define PROBE_PLACES 5
#define PROBE_TRUST 6
#include "probes.glsl"
#include "sea_light.glsl"
layout(set = 0, binding = 8) uniform sampler2D u_Depth;
layout(set = 0, binding = 9) uniform sampler2D u_RT0;
layout(set = 0, binding = 10) uniform sampler2D u_RT1;
layout(set = 0, binding = 11) uniform sampler2D u_RT2;
struct SurfaceLighting { vec4 specular, scatter, params; };
layout(std140, set = 0, binding = 12) uniform SurfaceLightingLut { SurfaceLighting surfaces[16]; } u_Lut;
#define VIEW 13
#include "view.glsl"
layout(set = 0, binding = 14, rgba16f) uniform image2D u_Picture; // the lit scene
layout(set = 0, binding = 15) uniform sampler2D u_From;
layout(set = 0, binding = 16, rgba16f) uniform writeonly image2D u_To;

struct Shiny {
    vec3 p, n, v, f0;
    float roughness, grazing, away; // grazing: how much brighter it gets at flat angles
};

// The surface at a pixel, as deferred_lighting.frag sees it. False: sky, or one that reflects nothing.
bool ShinyAt(ivec2 pixel, out Shiny s) {
    float depth = texelFetch(u_Depth, pixel, 0).r;
    if (depth <= 0.0) return false;
    vec4 normal = texelFetch(u_RT1, pixel, 0), surface = texelFetch(u_RT2, pixel, 0);
    SurfaceLighting lut = u_Lut.surfaces[min(uint(surface.b * 255.0 + 0.5), 15u)];
    s.f0 = mix(0.08 * surface.g * lut.specular.rgb, texelFetch(u_RT0, pixel, 0).rgb * surface.g, lut.specular.a);
    s.grazing = lut.params.x;
    if (max(max(s.f0.r, s.f0.g), max(s.f0.b, s.grazing * surface.g)) < 1e-3) return false;
    s.p = ViewPlace((vec2(pixel) + 0.5) / vec2(textureSize(u_Depth, 0)), depth);
    s.n = normalize(normal.rgb * 2.0 - 1.0);
    s.v = u_View.camera.xyz - s.p;
    s.away = length(s.v);
    s.v /= max(s.away, 1e-4);
    float flat_ = 1.0 - max(dot(s.n, s.v), 0.0);
    s.roughness = mix(max(surface.r, 0.04), 1.0, normal.a * flat_ * flat_);
    return true;
}

// The pixel that stands for a block of 2 x 2.
ivec2 FullPixel(ivec2 small) { return min(small * 2, textureSize(u_Depth, 0) - 1); }
