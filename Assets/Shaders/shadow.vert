#version 450

layout(location = 0) in vec3 a_Position;

// 128 Bytes total: 64 bytes for Light ViewProj + 64 bytes for Model Matrix
layout(push_constant) uniform PushConstants {
    mat4 lightViewProj; // Offset 0
    mat4 model;         // Offset 64
} pc;

void main() {
    gl_Position = pc.lightViewProj * pc.model * vec4(a_Position, 1.0);
}