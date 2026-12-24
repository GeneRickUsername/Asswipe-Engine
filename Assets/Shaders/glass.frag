#version 450

// The glass nearest to the camera, in a buffer of its own (GlassPass.cs): the g-buffer keeps what is behind it. The rest of the same meshes
// isn't drawn here. glass.comp finds what is seen through it and in it, and any glass further back.

struct MaterialSlot { vec4 colorA, colorB, colorC, params, extra; }; // as in gbuffer.frag
layout(std430, set = 2, binding = 0) readonly buffer MaterialSlotBuffer { MaterialSlot materialSlots[]; };
const float SURFACE_GLASS = 5.0; // SurfaceMaterial.cs

layout(location = 1) in vec3 v_Normal;
layout(location = 6) flat in uint v_MaterialSlot;

layout(location = 0) out vec4 out_Normal; // xyz out of the glass, w how it bends light, below 0 where it is seen from within (0: no glass)
layout(location = 1) out vec4 out_Color;  // rgb how much of each colour it lets through

void main() {
    if (v_MaterialSlot == 0u) discard;
    MaterialSlot m = materialSlots[v_MaterialSlot - 1u];
    if (abs(m.params.w - SURFACE_GLASS) > 0.5) discard;
    out_Normal = vec4(normalize(v_Normal), gl_FrontFacing ? m.extra.y : -m.extra.y);
    // Grime and mud keep light out.
    out_Color = vec4(clamp(m.colorA.rgb, 0.0, 1.0) * (1.0 - 0.6 * m.params.x) * (1.0 - 0.9 * m.params.z), 1.0);
}
