#version 450

layout(location = 0) in vec3 a_Position;

layout(push_constant) uniform PushConstants {
    mat4 model;
} pc;

layout(set = 0, binding = 0) uniform LightSpaceBuffer {
    mat4 lightViewProj;
} u_Light;

void main() {
    gl_Position = u_Light.lightViewProj * pc.model * vec4(a_Position, 1.0);
}