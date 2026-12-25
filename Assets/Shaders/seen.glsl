// What a ray from something the camera sees shows (reflect_trace.comp, glass.comp). Include reflect.glsl, sky.glsl, random.glsl, glass.glsl
// and bounce.glsl before this.

// No single place may be so bright that it sparkles.
const float BRIGHTEST = 16.0;

vec3 Sky(vec3 dir) {
    // The sun itself is already there as a highlight.
    if (u_Air.sunLight.a > 0.5 || u_Air.space.w > 0.5) return min(SkyRadiance(dir, 0.002), vec3(4.0));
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
    vec4 clip = u_View.viewProj * vec4(p - u_View.camera.xyz, 1.0);
    if (clip.w <= 0.0 || dot(n, u_View.camera.xyz - p) <= 0.0) return false;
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
        vec3 direct = fully ? LightOf(p, hit.normal) : LightAt(p, hit.normal, min(u_Counts.activeLightCount, 256u), RandomOf(seed).x);
        light = (direct + Around(p, hit.normal) + hit.glow) * hit.color * u_View.camera.w;
    }
    light *= ray.kept;
    return true;
}
