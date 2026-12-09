#version 450

layout(location = 0) in vec2 v_Local;
layout(location = 1) in vec4 v_Color;

// G-buffer RT0 (albedo). The pipeline masks RT1 / RT2 off, so only the colour is blended in; the depth test against the
// g-buffer depth is done by the hardware.
layout(location = 0) out vec4 out_RT0;

void main() {
    // Soft ellipse filling the quad (round drops, long thin streaks).
    float d = length(v_Local);
    float alpha = v_Color.a * (1.0 - smoothstep(0.55, 1.0, d));
    if (alpha < 0.004) discard;
    out_RT0 = vec4(v_Color.rgb, alpha);
}
