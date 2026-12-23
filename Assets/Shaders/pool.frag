#version 450
// Follows the ray of the pixel through the box to the skin and writes its depth, so lighting sees the water's own top.
#include "glob.glsl"
#include "glob_surface.glsl"

layout(location = 0) in vec3 v_World;
layout(location = 1) flat in uint v_Index;
layout(location = 2) flat in float v_Top;

const int STEPS = 24;
const int HALVINGS = 6;

// Over the skin (> 0) or in the liquid (< 0).
float over(vec3 p) {
    vec3 on = onSurface(v_Index, p);
    return dot(p - on, puddles[v_Index].normalDepth.xyz) - heightOf(raggedAt(v_Index, on));
}

void main() {
    vec3 eye = pc.cameraPosition.xyz;
    vec3 ray = v_World - eye;
    float far = length(ray);
    ray /= far;

    // Where the ray enters the box.
    vec3 n = puddles[v_Index].normalDepth.xyz, u = puddles[v_Index].along.xyz, v = cross(u, n);
    vec3 from = eye - puddles[v_Index].centerReach.xyz;
    vec3 o = vec3(dot(from, u), dot(from, v), dot(from, n) - v_Top * 0.5);
    vec3 d = vec3(dot(ray, u), dot(ray, v), dot(ray, n));
    vec3 size = vec3(puddles[v_Index].centerReach.ww, v_Top * 0.5);
    d = mix(d, vec3(1e-6), lessThan(abs(d), vec3(1e-6)));
    vec3 enter = min((-size - o) / d, (size - o) / d);
    float near = max(0.0, max(enter.x, max(enter.y, enter.z)));

    float t = near;
    float before = over(eye + ray * near);
    for (int s = 1; s <= STEPS; s++) {
        float next = mix(near, far, float(s) / float(STEPS));
        float now = over(eye + ray * next);
        if ((before > 0.0) != (now > 0.0)) {
            float a = t, b = next;
            for (int h = 0; h < HALVINGS; h++) {
                float m = 0.5 * (a + b);
                if ((over(eye + ray * m) > 0.0) == (before > 0.0)) a = m; else b = m;
            }
            vec3 hit = eye + ray * (0.5 * (a + b));
            vec3 on = onSurface(v_Index, hit);
            Field f = raggedAt(v_Index, on);
            // Where another patch has the larger share, that one draws it.
            if (f.mine && f.total > pc.skin.x) {
                vec3 normal = skinNormal(v_Index, on);
                if (dot(normal, ray) > 0.0) normal = -normal; // seen from below
                vec4 clip = pc.viewProjection * vec4(hit - eye, 1.0);
                gl_FragDepth = clip.z / clip.w;
                writeLiquid(v_Index, f, smoothstep(0.0, 0.02, f.total - pc.skin.x), normal);
                return;
            }
        }
        before = now;
        t = next;
    }
    discard;
}
