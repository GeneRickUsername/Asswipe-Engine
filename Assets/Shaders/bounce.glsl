// The light that leaves a surface a ray has hit. Needs glass.glsl, lights[] and SunShare(p, toSun) declared before this. LAMP and LAMP_AT are for lamps
// that come from elsewhere.
#ifndef LAMP
#define LAMP DirectLight
#define LAMP_AT(i) lights[i]
#endif

// Distance falloff, windowed to reach 0 at the light's range, so culling a light past its range leaves no hard edge.
float RangeFalloff(float dist, float range) {
    float x = dist / max(range, 1e-4);
    float window = clamp(1.0 - x * x * x * x, 0.0, 1.0);
    return window * window / (1.0 + 0.09 * dist + 0.032 * dist * dist);
}

// What a lamp gives a surface if nothing is in the way: irradiance / pi.
vec3 LampOn(LAMP light, vec3 p, vec3 n) {
    vec3 toLight = light.position.xyz - p;
    float dist = length(toLight);
    if (dist > light.direction.w || dist < 1e-4) return vec3(0.0);
    vec3 L = toLight / dist;
    float share = RangeFalloff(dist, light.direction.w) * max(dot(n, L), 0.0);
    if (light.position.w > 1.5) share *= clamp((dot(-L, normalize(light.direction.xyz)) - light.params.y) / max(light.params.x - light.params.y, 1e-4), 0.0, 1.0);
    return light.color.rgb * light.color.a * share;
}

// The direct light on a surface, irradiance / pi, with shadows. Of the lamps only one is looked at closely, picked by how much it
// could give, and it stands for all: over many rays that comes to the same.
vec3 LightAt(vec3 p, vec3 n, uint count, float random) {
    vec3 sum = vec3(0.0), picked = vec3(0.0);
    float total = 0.0, strength = 0.0;
    uint lamp = 0u;
    for (uint i = 0u; i < count; i++) {
        LAMP light = LAMP_AT(i);
        if (light.position.w < 0.5) {
            vec3 L = normalize(-light.direction.xyz), share = SunShare(p, L) * max(dot(n, L), 0.0);
#ifdef LIGHT_FAST_OPAQUE
            if (share.x + share.y + share.z > 0.0) sum += light.color.rgb * light.color.a * share * LightThroughOpaqueMasked(p + n * 0.05, 0.001, L, 1000.0, 0xFFu);
#else
            if (share.x + share.y + share.z > 0.0) sum += light.color.rgb * light.color.a * share * LightThrough(p + n * 0.05, 0.001, L, 10000.0);
#endif
            continue;
        }
        vec3 gives = LampOn(light, p, n);
        float most = max(gives.r, max(gives.g, gives.b));
        if (most <= 0.0) continue;
        total += most;
        // One random number for all of them: what is left of it after each choice is random again.
        float chance = most / total;
        if (random < chance) {
            picked = gives; strength = most; lamp = i;
            random /= chance;
        } else random = (random - chance) / (1.0 - chance);
    }
    if (strength > 0.0) {
        vec3 toLight = LAMP_AT(lamp).position.xyz - p;
        float dist = length(toLight);
#ifdef LIGHT_FAST_OPAQUE
        sum += picked * (total / strength) * LightThroughOpaqueMasked(p + n * 0.05, 0.001, toLight / dist, max(dist - 0.1, 0.0), 0xFFu);
#else
        sum += picked * (total / strength) * LightThrough(p + n * 0.05, 0.001, toLight / dist, max(dist - 0.1, 0.0));
#endif
    }
    return sum;
}
