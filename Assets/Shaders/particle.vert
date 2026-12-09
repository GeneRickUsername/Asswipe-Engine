#version 450

struct Particle {
    vec4 positionSize;    // xyz world position, w size (m)
    vec4 velocityStretch; // xyz velocity (m/s), w seconds of motion to stretch along (0 = round billboard, < 0 = flat on the ground)
    vec4 color;
};

layout(std430, set = 0, binding = 0) readonly buffer ParticleBuffer {
    Particle particles[];
};

layout(push_constant) uniform PushConstants {
    mat4 viewProjection;
    vec4 cameraPosition;
} pc;

layout(location = 0) out vec2 v_Local; // -1..1 across the quad
layout(location = 1) out vec4 v_Color;

const vec2 CORNERS[6] = vec2[](vec2(-1, -1), vec2(1, -1), vec2(1, 1), vec2(-1, -1), vec2(1, 1), vec2(-1, 1));

void main() {
    Particle p = particles[gl_InstanceIndex];
    vec2 corner = CORNERS[gl_VertexIndex % 6];

    vec3 pos = p.positionSize.xyz;
    float size = p.positionSize.w;
    vec3 vel = p.velocityStretch.xyz;
    float stretch = p.velocityStretch.w;

    vec3 toCam = normalize(pc.cameraPosition.xyz - pos);
    float speed = length(vel);

    vec3 axis;
    vec3 side;
    float halfLength = size * 0.5;
    if (stretch < 0.0) {
        // Lying flat (blood stains on the floor).
        side = vec3(1, 0, 0);
        axis = vec3(0, 0, 1);
    } else if (stretch > 0.0 && speed > 0.001) {
        // Velocity-aligned streak: long along the motion, facing the camera around that axis.
        axis = vel / speed;
        side = cross(axis, toCam);
        if (dot(side, side) < 1e-8) side = cross(axis, abs(axis.y) < 0.99 ? vec3(0, 1, 0) : vec3(1, 0, 0));
        side = normalize(side);
        halfLength += speed * stretch * 0.5;
    } else {
        // Round billboard.
        side = cross(vec3(0, 1, 0), toCam);
        if (dot(side, side) < 1e-8) side = vec3(1, 0, 0);
        side = normalize(side);
        axis = normalize(cross(toCam, side));
    }

    vec3 world = pos + side * corner.x * size * 0.5 + axis * corner.y * halfLength;
    gl_Position = pc.viewProjection * vec4(world, 1.0);
    v_Local = corner;
    v_Color = p.color;
}
