// What puddle.frag and pool.frag share: the ragged edge, the skin's slope and writing the g-buffer.

// A tiling noise that eats into the edges.
layout(set = 0, binding = 1) uniform sampler2DArray u_Noise;

// The whole g-buffer, like the particles: albedo (RT0), normal (RT1) and the liquid material (RT2). Every target blends
// by its own alpha and the pipeline writes RGB only, so the ground's A channels stay.
layout(location = 0) out vec4 out_RT0;
layout(location = 1) out vec4 out_RT1;
layout(location = 2) out vec4 out_RT2;

// Keep in step with Liquid in Assets/Prototypes/Materials/SurfaceLighting.yml.
const float LIQUID_MATERIAL_ID = 15.0;
// Repeats of the noise per metre: broad lobes and a finer ragged rim.
const float BROAD = 0.55;
const float FINE = 1.7;

// Puts a point on the surface of patch i.
vec3 onSurface(uint i, vec3 p) {
    vec3 n = puddles[i].normalDepth.xyz;
    return p - n * dot(p - puddles[i].centerReach.xyz, n);
}

// The field with a ragged edge. The noise lies still on the surface, so neighbors read the same.
Field raggedAt(uint i, vec3 p) {
    Field f = fieldAt(i, p);
    vec3 u = puddles[i].along.xyz;
    vec3 v = cross(u, puddles[i].normalDepth.xyz);
    vec3 d = p - puddles[i].centerReach.xyz;
    vec2 uv = puddles[i].params.xy + vec2(dot(d, u), dot(d, v));
    float broad = textureLod(u_Noise, vec3(uv * BROAD, 0.0), 0.0).r - 0.5;
    float fine = textureLod(u_Noise, vec3(uv.yx * FINE, 0.0), 0.0).r - 0.5;
    f.total += (broad + fine * 0.35) * pc.skin.z * smoothstep(0.0, pc.skin.x, f.total);
    return f;
}

float heightOf(Field f) { return rise(f.total) * (f.level + pc.look.x); }

// The skin's normal at a point on the surface. A thin film gets a rim as high as pc.skin.w, so it catches the light.
vec3 skinNormal(uint i, vec3 p) {
    vec3 n = puddles[i].normalDepth.xyz;
    vec3 u = puddles[i].along.xyz;
    vec3 v = cross(u, n);
    float e = min(0.01, puddles[i].centerReach.w * 0.1);
    vec2 slope;
    Field a = raggedAt(i, p + u * e), b = raggedAt(i, p - u * e);
    slope.x = rise(a.total) * (a.level + pc.skin.w) - rise(b.total) * (b.level + pc.skin.w);
    a = raggedAt(i, p + v * e);
    b = raggedAt(i, p - v * e);
    slope.y = rise(a.total) * (a.level + pc.skin.w) - rise(b.total) * (b.level + pc.skin.w);
    return normalize(n - (u * slope.x + v * slope.y) / (2.0 * e));
}

void writeLiquid(uint i, Field f, float cover, vec3 normal) {
    // The deeper it is, the less shows through. A thin rim is clearer still.
    float clear = 1.0 - f.color.a * (0.7 + 0.3 * rise(f.total));
    float alpha = cover * (1.0 - pow(max(clear, 0.0), 1.0 + max(f.level, 0.0) * pc.look.y));
    if (alpha < 0.004) discard;
    // The material switches to liquid where it is solid (IDs do not blend).
    float solid = step(0.5, cover) * step(0.25, alpha);
    out_RT0 = vec4(f.color.rgb, alpha);
    out_RT1 = vec4(normal * 0.5 + 0.5, alpha);
    out_RT2 = vec4(puddles[i].params.z, puddles[i].params.w, LIQUID_MATERIAL_ID / 255.0, solid);
}
