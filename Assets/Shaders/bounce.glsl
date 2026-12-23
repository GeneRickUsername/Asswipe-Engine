// The light that leaves a surface a ray has hit. Needs u_Tlas, lights[] and SunShare() declared before this.

// Distance falloff, windowed to reach 0 at the light's range, so culling a light past its range leaves no hard edge.
float RangeFalloff(float dist, float range) {
    float x = dist / max(range, 1e-4);
    float window = clamp(1.0 - x * x * x * x, 0.0, 1.0);
    return window * window / (1.0 + 0.09 * dist + 0.032 * dist * dist);
}

bool visible(vec3 from, vec3 dir, float dist) {
    rayQueryEXT q;
    rayQueryInitializeEXT(q, u_Tlas, gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT, 0xFF, from, 0.001, dir, dist);
    while (rayQueryProceedEXT(q)) {}
    return rayQueryGetIntersectionTypeEXT(q, true) == gl_RayQueryCommittedIntersectionNoneEXT;
}

// What a lamp gives a surface if nothing is in the way: irradiance / pi.
vec3 LampOn(DirectLight light, vec3 p, vec3 n) {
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
        if (lights[i].position.w < 0.5) {
            vec3 L = normalize(-lights[i].direction.xyz), share = SunShare() * max(dot(n, L), 0.0);
            if (share.x + share.y + share.z > 0.0 && visible(p + n * 0.05, L, 10000.0)) sum += lights[i].color.rgb * lights[i].color.a * share;
            continue;
        }
        vec3 light = LampOn(lights[i], p, n);
        float most = max(light.r, max(light.g, light.b));
        if (most <= 0.0) continue;
        total += most;
        // One random number for all of them: what is left of it after each choice is random again.
        float chance = most / total;
        if (random < chance) {
            picked = light; strength = most; lamp = i;
            random /= chance;
        } else random = (random - chance) / (1.0 - chance);
    }
    if (strength > 0.0) {
        vec3 toLight = lights[lamp].position.xyz - p;
        float dist = length(toLight);
        if (visible(p + n * 0.05, toLight / dist, max(dist - 0.1, 0.0))) sum += picked * (total / strength);
    }
    return sum;
}
