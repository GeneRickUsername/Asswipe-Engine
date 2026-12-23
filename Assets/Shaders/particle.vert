#version 450

struct Particle {
    vec4 positionSize;    // xyz position, measured from a point near the camera, w size (m)
    vec4 velocityStretch; // xyz velocity (m/s), w seconds of motion to stretch along (0 = round billboard, < 0 = flat on the ground)
    vec4 color;
    vec4 material;        // x roughness, y specular (the liquid's g-buffer values)
};

layout(std430, set = 0, binding = 0) readonly buffer ParticleBuffer {
    Particle particles[];
};

layout(push_constant) uniform PushConstants {
    mat4 viewProjection; // for places measured from the camera
    vec4 cameraPosition; // measured from the same point
} pc;

layout(location = 0) out vec2 v_Local; // -1..1 across the quad
layout(location = 1) out vec4 v_Color;
layout(location = 2) out vec3 v_Side;
layout(location = 3) out vec3 v_Axis;
layout(location = 4) out vec3 v_Facing;
layout(location = 5) out vec4 v_Material;
layout(location = 6) flat out uint v_Shape;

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
    vec3 facing = toCam;
    uint shape = 0u;
    float halfLength = size * 0.5;
    if (stretch < 0.0) {
        // Lying flat (blood stains on the floor).
        side = vec3(1, 0, 0);
        axis = vec3(0, 0, 1);
        facing = vec3(0, 1, 0);
        shape = 2u;
    } else if (stretch > 0.0 && speed > 0.001) {
        // Velocity-aligned streak: long along the motion, facing the camera around that axis.
        axis = vel / speed;
        side = cross(axis, toCam);
        if (dot(side, side) < 1e-8) side = cross(axis, abs(axis.y) < 0.99 ? vec3(0, 1, 0) : vec3(1, 0, 0));
        side = normalize(side);
        halfLength += speed * stretch * 0.5;
        facing = normalize(cross(side, axis));
        if (dot(facing, toCam) < 0.0) facing = -facing;
        shape = 1u;
    } else {
        // Round billboard.
        side = cross(vec3(0, 1, 0), toCam);
        if (dot(side, side) < 1e-8) side = vec3(1, 0, 0);
        side = normalize(side);
        axis = normalize(cross(toCam, side));
    }

    vec3 world = pos + side * corner.x * size * 0.5 + axis * corner.y * halfLength;
    gl_Position = pc.viewProjection * vec4(world - pc.cameraPosition.xyz, 1.0);
    v_Local = corner;
    v_Color = p.color;
    v_Side = side;
    v_Axis = axis;
    v_Facing = facing;
    v_Material = p.material;
    v_Shape = shape;
}
