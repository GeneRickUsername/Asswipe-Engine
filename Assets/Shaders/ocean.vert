#version 450

// The sea as rings round the point below the eye, close together there and wide apart at the horizon. There is no vertex buffer.
#include "ocean.glsl"

layout(push_constant) uniform PushConstants { mat4 viewProj; } pc;

layout(location = 0) out vec3 v_Offset; // where the water would be without waves, from the point below the eye
layout(location = 1) out vec3 v_Up;
layout(location = 2) out vec3 v_FromEye;
layout(location = 3) flat out uint v_Sea;

const float TAU = 6.28318530718;

void main() {
    Sea sea = seas[gl_InstanceIndex];
    uint row = sea.grid.y + 1u;
    float ring = float(gl_VertexIndex / row), spoke = float(gl_VertexIndex % row), radius = sea.east.w;
    float high = max(abs(sea.up.w), 1.5), wide = asinh(radius * sea.north.w / high) / float(sea.grid.x);
    float far = high * sinh(ring * wide), angle = far / radius, turned = spoke / float(sea.grid.y) * TAU;
    vec3 way = sea.east.xyz * cos(turned) + sea.north.xyz * sin(turned);
    float half_ = sin(angle * 0.5);
    vec3 n = normalize(sea.up.xyz * cos(angle) + way * sin(angle));
    vec3 offset = way * radius * sin(angle) - sea.up.xyz * radius * 2.0 * half_ * half_;
    vec3 place = offset - sea.up.xyz * sea.up.w;
    float away = length(place);

    vec3 shift = vec3(0.0);
    if (away < sea.look.y) {
        float depth = textureLod(u_Depth, n, 0.0).r, apart = max(far * TAU / float(sea.grid.y), wide * sqrt(high * high + far * far));
        vec3 weights = Sides(n), u, v;
        for (int side = 0; side < 3; side++) {
            if (weights[side] <= 0.0) continue;
            Axes(side, n, u, v);
            for (int c = 0; c < 3; c++) {
                // Waves that no longer fit between two points are left to the normals.
                float level = log2(max(apart * POINTS / sea.tile[c].w, 1.0));
                vec3 wave = textureLod(u_Shift, vec3(InTile(sea, c, side, offset, u, v), float(c)), level).xyz * weights[side] * Kept(sea, c, depth, away);
                vec3 along = (u * wave.x + v * wave.z) * sea.look.x;
                shift += along - n * dot(along, n) + n * wave.y;
            }
        }
    }
    v_Offset = offset;
    v_Up = n;
    v_FromEye = place + shift;
    v_Sea = gl_InstanceIndex;
    gl_Position = pc.viewProj * vec4(Turn(sea.turn, v_FromEye), 1.0);
}
