#version 450
// A film of a few millimetres: a quad on the surface, as wide as the patch's field reaches.
#include "glob.glsl"

layout(location = 0) out vec3 v_World;
layout(location = 1) flat out uint v_Index;

const vec2 CORNERS[6] = vec2[](vec2(-1, -1), vec2(1, -1), vec2(1, 1), vec2(-1, -1), vec2(1, 1), vec2(-1, 1));

void main() {
    Puddle p = puddles[gl_InstanceIndex];
    vec2 corner = CORNERS[gl_VertexIndex % 6] * p.centerReach.w;
    vec3 n = p.normalDepth.xyz;
    v_World = p.centerReach.xyz + p.along.xyz * corner.x + cross(p.along.xyz, n) * corner.y + n * (pc.look.x + p.normalDepth.w);
    v_Index = gl_InstanceIndex;
    gl_Position = pc.viewProjection * vec4(v_World - pc.cameraPosition.xyz, 1.0);
}
