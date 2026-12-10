#version 450

layout(location = 0) in vec2 v_Local;
layout(location = 1) in vec4 v_Color;
layout(location = 2) in vec3 v_Side;     // world: across the quad
layout(location = 3) in vec3 v_Axis;     // world: along the quad
layout(location = 4) in vec3 v_Facing;   // world: out of the quad (toward the camera; up for a stain)
layout(location = 5) in vec4 v_Material; // x roughness, y specular
layout(location = 6) flat in uint v_Shape; // 0 round drop, 1 streak, 2 lying flat

// The whole g-buffer, like any surface: albedo (RT0), the drop's own normal (RT1) and liquid material (RT2). Each target
// blends by its own alpha, and the pipeline writes only RGB, so every target's A (opacity, view roughness, SSS) stays the
// surface's. The material ID does not blend (a mix of two IDs is a third material), so RT2 switches over hard where the
// drop is solid; the normal and the colour fade in with its soft edge. The hardware depth test against the g-buffer depth
// hides particles behind walls and characters; they write no depth.
layout(location = 0) out vec4 out_RT0;
layout(location = 1) out vec4 out_RT1;
layout(location = 2) out vec4 out_RT2;

// Keep in step with Liquid in Assets/Prototypes/Materials/SurfaceLighting.yml.
const float LIQUID_MATERIAL_ID = 15.0;

void main() {
    // Soft ellipse filling the quad (round drops, long thin streaks).
    float d = length(v_Local);
    float shape = 1.0 - smoothstep(0.55, 1.0, d);
    float alpha = v_Color.a * shape;
    if (alpha < 0.004) discard;

    // The drop's surface: a bead (sphere) facing the camera, a streak's cylinder, or a stain's shallow dome.
    vec3 N;
    if (v_Shape == 1u) {
        float x = clamp(v_Local.x, -1.0, 1.0);
        N = v_Side * x + v_Facing * sqrt(max(0.0, 1.0 - x * x));
    } else if (v_Shape == 2u) {
        N = v_Facing + (v_Side * v_Local.x + v_Axis * v_Local.y) * 0.35;
    } else {
        float r2 = min(dot(v_Local, v_Local), 1.0);
        N = v_Side * v_Local.x + v_Axis * v_Local.y + v_Facing * sqrt(1.0 - r2);
    }
    N = normalize(N);

    // Solid enough to be the material here: the core of the shape, unless the whole particle has faded out.
    float solid = step(0.5, shape) * step(0.25, v_Color.a);

    out_RT0 = vec4(v_Color.rgb, alpha);
    out_RT1 = vec4(N * 0.5 + 0.5, alpha);
    out_RT2 = vec4(v_Material.x, v_Material.y, LIQUID_MATERIAL_ID / 255.0, solid);
}
