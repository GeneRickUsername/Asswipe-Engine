// What a ray from something the camera sees shows (reflect_trace.comp, glass.comp). Include reflect.glsl, sky.glsl, random.glsl, glass.glsl
// and bounce.glsl before this.

// No single place may be so bright that it sparkles.
const float BRIGHTEST = 16.0;

vec3 Sky(vec3 dir) {
    // The sun itself is already there as a highlight.
    float airOn = u_Air.sunLight.a;
    float spaceOn = u_Air.space.w;
    if (airOn > 0.5 || spaceOn > 0.5) return min(SkyRadiance(dir, 0.002), vec3(4.0));
    return u_View.ambient.rgb;
}

vec3 Around(vec3 p, vec3 n) {
    vec3 light;
    float known = u_View.sun.w > 0.5 ? ProbeLight(p, n, light) : 0.0;
    vec3 rest = u_ProbePlaces.skyLight.a > 0.5 ? min(u_View.ambient.rgb, u_ProbePlaces.skyLight.rgb) : u_View.ambient.rgb;
    return mix(rest * SeaLeavesSky(p), light / PI, known);
}

// The light of a place the camera sees, from the picture. False when something else is in front of it.
bool InPicture(vec3 p, vec3 n, out vec3 light) {
    vec3 camPos = u_View.camera.xyz;
    vec4 clip = u_View.viewProj * vec4(p - camPos, 1.0);
    if (clip.w <= 0.0 || dot(n, camPos - p) <= 0.0) return false;
    vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThanEqual(uv, vec2(1.0)))) return false;
    ivec2 pixel = ivec2(uv * vec2(textureSize(u_Depth, 0)));
    float depth = texelFetch(u_Depth, pixel, 0).r;
    if (depth <= 0.0) return false;
    float away = distance(p, u_View.camera.xyz);
    if (distance(ViewPlace(uv, depth), p) > 0.03 + away * 0.01) return false;
    light = imageLoad(u_Picture, pixel).rgb;
    return true;
}

// All the direct light on a surface, every lamp with its own shadow: no noise, but slower than LightAt.
vec3 LightOf(vec3 p, vec3 n) {
    vec3 sum = vec3(0.0);
    uint count = min(u_Counts.activeLightCount, 256u);
    for (uint i = 0u; i < count; i++) {
        DirectLight light = lights[i];
        bool sun = light.position.w < 0.5;
        vec3 way = sun ? -light.direction.xyz : light.position.xyz - p;
        float far = sun ? 10000.0 : max(length(way) - 0.1, 0.0);
        way = normalize(way);
        vec3 gives = sun ? light.color.rgb * light.color.a * SunShare(p, way) * max(dot(n, way), 0.0) : LampOn(light, p, n);
        if (max(gives.r, max(gives.g, gives.b)) > 1e-4) sum += gives * LightThrough(p + n * 0.05, 0.001, way, far);
    }
    return sum;
}

// The light that comes along a ray, bent and coloured by glass on its way, as bright as the picture has it. `ray` ends where it hit.
// `fully`: with all lamps, and not from the picture where that is enlarged, since it would be blurred.
// False: it hit nothing, and the light is the sky's.
bool Seen(inout GlassRay ray, float far, bool fully, uvec3 seed, out vec3 light) {
    Hit hit;
    if (!GlassFollow(ray, 0.001, far, hit)) {
        light = Sky(ray.dir) * u_View.camera.w * ray.kept;
        return false;
    }
    if (hit.glass || fully && ray.larger > 1.25 || !InPicture(ray.from, hit.normal, light)) {
        vec3 p = ray.from + hit.normal * 0.02;
        vec3 n = hit.normal;
        if (hit.water) {
            // Use true planet-up surface normal (not sloped seabed) + time-animated scrolling waves (u_View.halo.y = seconds)
            vec3 up = length(u_View.up.xyz) > 0.5 ? normalize(u_View.up.xyz) : vec3(0.0, 1.0, 0.0);
            float t = u_View.halo.y;
            vec2 wp = (ray.from + u_View.camera.xyz).xz;
            float w1 = HitNoise(wp * 0.22 + vec2(t * 0.55, t * 0.28)) - 0.5;
            float w2 = HitNoise(wp * 0.85 + vec2(-t * 0.80, t * 0.65)) - 0.5;
            float w3 = HitNoise(wp * 2.60 + vec2(t * 1.15, -t * 0.90)) - 0.5;
            vec3 grad = vec3(w1 * 0.14 + w2 * 0.09 + w3 * 0.05, 0.0, w2 * 0.12 - w1 * 0.08 + w3 * 0.05);
            n = normalize(up + grad);
            if (dot(n, ray.dir) > 0.0) n = -n;
        }
        vec3 direct = fully ? LightOf(p, n) : LightAt(p, n, min(u_Counts.activeLightCount, 256u), RandomOf(seed).x);
        // Full Fox-Engine material reflectivity for far-off TLAS reflection hits (metallic F0, roughness, Fresnel sky env)!
        SurfaceLighting hitLut = u_Lut.surfaces[min(hit.materialId, 15u)];
        float hitRough = max(hit.roughness, 0.04);
        float hitMetal = hitLut.specular.a * clamp(hit.specular, 0.0, 1.0);
        float hitDiffW = mix(1.0, hitLut.params.y, hitMetal);
        vec3 hitF0 = mix(0.08 * hit.specular * hitLut.specular.rgb, hit.color * hit.specular, hitLut.specular.a);
        vec3 hitV = -ray.dir;
        float hitNdotV = clamp(dot(n, hitV), 0.0, 1.0);
        vec3 reflDir = reflect(ray.dir, n);

        // Match deferred_lighting.frag Lambertian BRDF (albedo / PI) weighted by metalness diffuseWeight
        light = ((direct / PI + Around(p, n)) * hitDiffW + hit.glow) * hit.color * u_View.camera.w;
        if (hit.water) {
            // Fresnel sky reflection + animated sun specular glints on moving ocean waves
            float fresnel = 0.04 + 0.96 * pow(1.0 - hitNdotV, 4.0);
            vec3 skyRefl = Sky(reflDir) * u_View.camera.w;
            light = mix(light, skyRefl, fresnel * 0.82);
            // Sun sparkle on waves
            uint count = min(u_Counts.activeLightCount, 8u);
            for (uint i = 0u; i < count; i++) {
                DirectLight dl = lights[i];
                if (dl.position.w < 0.5) {
                    vec3 toSun = normalize(-dl.direction.xyz);
                    float spec = pow(max(dot(reflDir, toSun), 0.0), 180.0);
                    light += dl.color.rgb * dl.color.a * SunShare(p, toSun) * spec * 1.8 * u_View.camera.w;
                    break;
                }
            }
        } else if (dot(hitF0, vec3(1.0)) > 1e-4 && hitRough < 0.80) {
            float gloss = 1.0 - hitRough;
            float fresEnv = pow(1.0 - hitNdotV, 5.0) * hitLut.params.x;
            vec3 Fenv = hitF0 + (max(vec3(gloss), hitF0) - hitF0) * fresEnv;
            vec3 envRefl = mix(Around(p, reflDir), Sky(reflDir), gloss * gloss) * u_View.camera.w;
            light += Fenv * envRefl * (gloss * gloss);
            // Direct sun specular highlight on distant reflective metals/surfaces
            uint count = min(u_Counts.activeLightCount, 8u);
            float hitShin = clamp(2.0 / (hitRough * hitRough * hitRough * hitRough) - 2.0, 1.0, 1024.0);
            for (uint i = 0u; i < count; i++) {
                DirectLight dl = lights[i];
                if (dl.position.w < 0.5) {
                    vec3 toSun = normalize(-dl.direction.xyz);
                    float ndotl = max(dot(n, toSun), 0.0);
                    if (ndotl > 0.0) {
                        vec3 H = normalize(toSun + hitV);
                        float spec = pow(max(dot(n, H), 0.0), hitShin) * (hitShin + 8.0) / 25.1327;
                        light += hitF0 * spec * dl.color.rgb * dl.color.a * SunShare(p, toSun) * ndotl * u_View.camera.w;
                    }
                    break;
                }
            }
        }
    }
    light *= ray.kept;
    return true;
}
