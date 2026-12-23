// The light that leaves a surface a ray has hit. Needs u_Tlas, lights[] and SunShare() declared before this.

// Distance falloff, windowed to reach 0 at the light's range, so culling a light past its range leaves no hard edge.
float RangeFalloff(float dist, float range) {
    float x = dist / max(range, 1e-4);
    float window = clamp(1.0 - x * x * x * x, 0.0, 1.0);
    return window * window / (1.0 + 0.09 * dist + 0.032 * dist * dist);
}

bool visible(vec3 from, vec3 dir, float dist, uint mask) {
    rayQueryEXT q;
    rayQueryInitializeEXT(q, u_Tlas, gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT, mask, from, 0.001, dir, dist);
    while (rayQueryProceedEXT(q)) {}
    return rayQueryGetIntersectionTypeEXT(q, true) == gl_RayQueryCommittedIntersectionNoneEXT;
}

// One light on a surface: irradiance / pi. Local lights only throw shadows when asked to, since the live rays can't afford it.
vec3 LightOn(DirectLight light, vec3 p, vec3 n, uint mask, bool shadows) {
    uint type = uint(light.position.w);
    vec3 L;
    vec3 share = vec3(1.0);
    float dist = 10000.0;
    if (type == 0u) {
        L = normalize(-light.direction.xyz);
        share = SunShare();
    } else {
        vec3 toLight = light.position.xyz - p;
        dist = length(toLight);
        if (dist > light.direction.w || dist < 1e-4) return vec3(0.0);
        L = toLight / dist;
        share *= RangeFalloff(dist, light.direction.w);
        if (type == 2u) {
            float theta = dot(-L, normalize(light.direction.xyz));
            share *= clamp((theta - light.params.y) / max(light.params.x - light.params.y, 1e-4), 0.0, 1.0);
        }
    }
    float ndl = dot(n, L);
    if (ndl <= 0.0 || share.x + share.y + share.z <= 0.0) return vec3(0.0);
    if ((type == 0u || shadows) && !visible(p + n * 0.05, L, max(dist - 0.1, 0.0), mask)) return vec3(0.0);
    return light.color.rgb * light.color.a * share * ndl;
}
