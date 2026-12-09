#version 450

layout(set = 0, binding = 1) uniform sampler2D u_SceneDepth;

layout(location = 0) in vec2 v_Local;
layout(location = 1) in vec4 v_Color;

layout(location = 0) out vec4 out_Color;

void main() {
    // Hidden behind the g-buffer (same projection, so the raw depths compare directly).
    float sceneDepth = texelFetch(u_SceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    if (gl_FragCoord.z > sceneDepth) discard;

    // Soft ellipse filling the quad (round drops, long thin streaks).
    float d = length(v_Local);
    float alpha = v_Color.a * (1.0 - smoothstep(0.55, 1.0, d));
    if (alpha < 0.004) discard;
    out_Color = vec4(v_Color.rgb, alpha);
}
