#version 450
// Deeper liquid: a box from the surface up to the highest level near the patch. Only the sides that face away from the
// eye are drawn, so each pixel comes once and it still works with the eye inside.
#include "glob.glsl"

layout(location = 0) out vec3 v_World;
layout(location = 1) flat out uint v_Index;
layout(location = 2) flat out float v_Top;

const vec2 CORNERS[6] = vec2[](vec2(-1, -1), vec2(1, -1), vec2(1, 1), vec2(-1, -1), vec2(1, 1), vec2(-1, 1));

void main() {
    uint i = gl_InstanceIndex;
    Puddle p = puddles[i];
    vec3 n = p.normalDepth.xyz, u = p.along.xyz, v = cross(u, n);
    float top = p.normalDepth.w;
    for (int k = 0; k < NEAR; k++) {
        int away = nearStep(i, k);
        if (away == 0) break;
        uint j = uint(int(i) + away);
        if (sameSurface(i, j)) top = max(top, puddles[j].normalDepth.w + dot(puddles[j].centerReach.xyz - p.centerReach.xyz, n));
    }
    top += pc.look.x + 0.001;

    // Around the middle of the box: which axis this side faces, and which way.
    int side = gl_VertexIndex / 6;
    vec2 corner = CORNERS[gl_VertexIndex % 6];
    float way = (side & 1) == 0 ? 1.0 : -1.0;
    vec3 at = side < 2 ? vec3(way, corner) : side < 4 ? vec3(corner.x, way, corner.y) : vec3(corner, way);
    vec3 facing = side < 2 ? u * way : side < 4 ? v * way : n * way;
    vec3 middle = p.centerReach.xyz + n * top * 0.5;
    vec3 size = vec3(p.centerReach.ww, top * 0.5);

    v_World = middle + u * at.x * size.x + v * at.y * size.y + n * at.z * size.z;
    v_Index = i;
    v_Top = top;
    float half_ = side < 4 ? size.x : size.z;
    bool faces = dot(pc.cameraPosition.xyz - (middle + facing * half_), facing) > 0.0;
    gl_Position = faces ? vec4(0.0, 0.0, 0.0, 1.0) : pc.viewProjection * vec4(v_World - pc.cameraPosition.xyz, 1.0);
}
