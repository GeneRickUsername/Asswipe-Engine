// What the sea leaves of the light on its way down (SeaLight.cs). Include probes.glsl before this. Holes below sea level under dry land count as
// under water here, so only light from the sky and the sun is asked about, which hardly gets there.
#include "water.glsl"

// How high a place is over the still sea (m). Worked out from the camera, so that it is right to the millimetre on a planet of any size.
float SeaOver(vec3 p) {
    vec3 way = p - u_ProbePlaces.seaFrom.xyz;
    float radius = u_ProbePlaces.seaFrom.w, up = dot(way, u_ProbePlaces.seaUp.xyz), high = u_ProbePlaces.seaUp.w + up;
    vec3 aside = way - u_ProbePlaces.seaUp.xyz * up;
    float more = high * (2.0 * radius + high) + dot(aside, aside);
    return more / (sqrt(max(radius * radius + more, 0.0)) + radius);
}
float SeaDepth(vec3 p) { return u_ProbePlaces.seaFrom.w <= 0.0 ? 0.0 : max(-SeaOver(p), 0.0); }
vec3 SeaUpAt(vec3 p) { return normalize(u_ProbePlaces.seaUp.xyz * (u_ProbePlaces.seaFrom.w + u_ProbePlaces.seaUp.w) + (p - u_ProbePlaces.seaFrom.xyz)); }

// Of sunlight that comes from a side. The surface bends it, so it never comes down flat.
vec3 SeaLeavesSun(vec3 p, vec3 toSun) {
    float depth = SeaDepth(p);
    if (depth <= 0.0) return vec3(1.0);
    float up = max(dot(SeaUpAt(p), toSun), 0.0);
    return WaterLeaves(u_ProbePlaces.seaTakes.rgb, depth / sqrt(1.0 - (1.0 - up * up) / (WATER_BENDS * WATER_BENDS)));
}

// Of the light of the whole sky, which comes down at all angles.
vec3 SeaLeavesSky(vec3 p) { return WaterLeaves(u_ProbePlaces.seaTakes.rgb, SeaDepth(p) * 1.2); }

// Of the sky's light along a straight line from a place under water.
vec3 SeaLeavesAlong(vec3 p, vec3 dir) {
    float depth = SeaDepth(p);
    return depth <= 0.0 ? vec3(1.0) : WaterLeaves(u_ProbePlaces.seaTakes.rgb, depth / max(dot(SeaUpAt(p), dir), 1e-3));
}
