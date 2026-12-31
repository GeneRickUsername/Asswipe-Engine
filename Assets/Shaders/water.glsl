#ifndef WATER_GLSL
#define WATER_GLSL
// How light gets through water. Nothing is bound here, so anything can include it.
const float WATER_BENDS = 1.333;

// What is left of light that has been through water, by colour (Beer and Lambert).
vec3 WaterLeaves(vec3 takes, float far) { return exp(-takes * max(far, 0.0)); }

// What reaches the eye of a light in or under water, and what the murk on the way adds. That is lit from above, so there is less of it the deeper it is.
// takes: the share of each colour a metre takes. murk: rgb its light right under the surface, w how much of it a metre adds and hides.
// from: how deep the eye's end is (m), down: how many metres deeper each metre of the way gets, far: how long the way is (m).
vec3 WaterBetween(vec3 light, vec3 takes, vec4 murk, float from, float down, float far) {
    vec3 hides = takes + murk.w, rate = max(hides + takes * down, vec3(1e-5));
    return light * exp(-hides * far) + murk.rgb * murk.w * WaterLeaves(takes, from) * (1.0 - exp(-rate * far)) / rate;
}
#endif
