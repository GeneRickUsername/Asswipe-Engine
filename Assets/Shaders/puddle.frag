#version 450
// A film painted onto the surface: no march, only the field at this point.
#include "glob.glsl"
#include "glob_surface.glsl"

layout(location = 0) in vec3 v_World;
layout(location = 1) flat in uint v_Index;

void main() {
    vec3 p = onSurface(v_Index, v_World);
    Field f = raggedAt(v_Index, p);
    float aa = fwidth(f.total) * 1.2 + 1e-4;
    if (!f.mine) discard;
    float cover = smoothstep(pc.skin.x - aa, pc.skin.x + aa, f.total);
    if (cover < 0.004) discard;
    writeLiquid(v_Index, f, cover, skinNormal(v_Index, p));
}
