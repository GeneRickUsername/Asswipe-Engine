#version 460
#extension GL_EXT_ray_query : require
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference_uvec2 : require
#extension GL_GOOGLE_include_directive : require
#include "wormhole.glsl"

// Lights the views, six from each point, each six below the ones before: the sun and the nearest lamps with their shadows, those that shine
// through the mouth from its other side, and the bounced light that is remembered there, or an even light from all sides where none is yet.
// Simpler than deferred_lighting.frag, which needs tables that are only made for the camera.
layout(set = 0, binding = 0) uniform sampler2D u_RT0;
layout(set = 0, binding = 1) uniform sampler2D u_RT1;
layout(set = 0, binding = 2) uniform sampler2D u_RT2;
layout(set = 0, binding = 3) uniform sampler2D u_Depth;
layout(set = 1, binding = 0) uniform accelerationStructureEXT u_Scene;

#include "glow.glsl"
#define PROBE_LIGHT 10
#define PROBE_TABLE 11
#define PROBE_PLACES 12
#define PROBE_TRUST 13
#include "probes.glsl"
#define MOUTHS 14
#include "mouths.glsl"

const float PI = 3.14159265359;
#define HIT_THINGS 9
#include "hit.glsl"
#define GLASS_SCENE u_Scene
#define GLASS_PASSES int(holes[pc.at.x].views[0].skyLevel.w)
#include "glass.glsl"

layout(location = 0) out vec4 out_Color;

float RangeFalloff(float dist, float range) {
    float x = dist / max(range, 1e-4);
    float window = clamp(1.0 - x * x * x * x, 0.0, 1.0);
    return window * window / (1.0 + 0.09 * dist + 0.032 * dist * dist);
}

void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    int size = int(holes[pc.at.x].views[0].capture.w);
    ivec2 cell = pixel / size;
    if (cell.x > 2 || cell.y > 7) discard;
    int at6 = cell.y / 2, face = (cell.y % 2) * 3 + cell.x;
    vec2 uv = (vec2(pixel - cell * size) + 0.5) / float(size);
    float depth = texelFetch(u_Depth, pixel, 0).r;
    vec4 place = holes[pc.at.x].views[at6].fromFace[face] * vec4(uv * 2.0 - 1.0, max(depth, 1e-6), 1.0);
    vec3 at = place.xyz / place.w;
    float exposure = holes[pc.at.x].up.w;
    if (depth <= 0.0) {
        float high = normalize(at).y;
        vec3 sky = high > 0.0 ? mix(holes[pc.at.x].views[at6].skyLevel.rgb, holes[pc.at.x].views[at6].skyUp.rgb, sqrt(high)) : holes[pc.at.x].views[at6].skyDown.rgb;
        out_Color = vec4(sky * exposure, SKY);
        return;
    }
    vec3 albedo = texelFetch(u_RT0, pixel, 0).rgb;
    vec3 normal = normalize(texelFetch(u_RT1, pixel, 0).rgb * 2.0 - 1.0);
    vec4 surface = texelFetch(u_RT2, pixel, 0);
    vec3 toEye = -normalize(at);
    float shine = exp2(10.0 * (1.0 - surface.r) + 1.0);
    vec3 there = holes[pc.at.x].views[at6].capture.xyz + at, from = there + normal * 0.02, bounced;
    int side = int(holes[pc.at.x].views[at6].skyDown.w);
    float known = ProbeLightOn(side, there, normal, bounced);
    vec3 light = albedo * (mix(holes[pc.at.x].views[at6].ambient.rgb, bounced / PI, known) + GlowOf(texelFetch(u_RT0, pixel, 0).a));
    bool traces = holes[pc.at.x].views[at6].ambient.w > 0.5;
    for (int i = 0; i < int(holes[pc.at.x].views[at6].skyUp.w); i++) {
        FarLight lamp = holes[pc.at.x].views[at6].lights[i];
        vec3 way = -lamp.direction.xyz;
        float far = 1000.0, strength = 1.0;
        if (lamp.place.w > 0.5) {
            way = lamp.place.xyz - at;
            far = length(way);
            way /= max(far, 1e-4);
            strength = RangeFalloff(far, lamp.direction.w);
            if (lamp.place.w > 1.5) strength *= smoothstep(lamp.cone.y, lamp.cone.x, dot(-way, lamp.direction.xyz));
        }
        float facing = dot(normal, way);
        if (facing <= 0.0 || strength <= 1e-4) continue;
        vec3 arrives = traces ? LightThrough(from, 0.0, way, far - 0.05) : vec3(1.0);
        if (arrives == vec3(0.0)) continue;
        float glint = pow(max(dot(normal, normalize(way + toEye)), 0.0), shine) * (shine + 8.0) / 25.0 * 0.08 * surface.g;
        light += (albedo + glint) * lamp.color.rgb * strength * facing * arrives;
    }
    uint set = uint(u_ProbePlaces.look.z);
    ivec2 mouths = MouthsOn(set, side);
    for (int mouth = mouths.x; mouth < mouths.x + mouths.y; mouth++)
        for (int i = 0; i < int(u_Mouths[set].mouths[mouth].ambient.w); i++) {
            Shine lamp;
            if (!MouthShine(set, mouth, i, there, lamp)) continue;
            float facing = dot(normal, lamp.way);
            if (facing <= 0.0) continue;
            vec3 arrives = vec3(1.0);
            if (traces) {
                arrives = LightThrough(from, 0.0, lamp.way, max(lamp.far - 0.05, 0.0));
                if (arrives != vec3(0.0)) arrives *= LightThrough(lamp.from, 0.0, lamp.back, max(lamp.farBack - 0.1, 0.0));
            }
            if (arrives == vec3(0.0)) continue;
            float glint = pow(max(dot(normal, normalize(lamp.way + toEye)), 0.0), shine) * (shine + 8.0) / 25.0 * 0.08 * surface.g;
            light += (albedo + glint) * lamp.light * facing * arrives;
        }
    out_Color = vec4(light * exposure, min(length(at), SKY));
}
