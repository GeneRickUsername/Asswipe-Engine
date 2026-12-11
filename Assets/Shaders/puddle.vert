#version 450

struct Puddle {
    vec4 centerRadius; // xyz world centre on the ground, w radius (m)
    vec4 color;        // linear RGBA, the fluids mixed by volume
    vec4 params;       // xy noise seed, z roughness, w specular
};

layout(std430, set = 0, binding = 0) readonly buffer PuddleBuffer {
    Puddle puddles[];
};

layout(push_constant) uniform PushConstants {
    mat4 viewProjection;
    vec4 cameraPosition;
} pc;

// The quad reaches past the puddle's radius so the noisy edge has room to push out.
const float REACH = 1.35;

layout(location = 0) out vec2 v_Uv;      // 0..1 across the quad (the shape texture)
layout(location = 1) flat out uint v_Index;

const vec2 CORNERS[6] = vec2[](vec2(-1, -1), vec2(1, -1), vec2(1, 1), vec2(-1, -1), vec2(1, 1), vec2(-1, 1));

void main() {
    Puddle p = puddles[gl_InstanceIndex];
    vec2 corner = CORNERS[gl_VertexIndex % 6];
    float half_ = p.centerRadius.w * REACH;
    vec3 world = p.centerRadius.xyz + vec3(corner.x * half_, 0.0, corner.y * half_);
    gl_Position = pc.viewProjection * vec4(world, 1.0);
    v_Uv = corner * 0.5 + 0.5;
    v_Index = gl_InstanceIndex;
}
