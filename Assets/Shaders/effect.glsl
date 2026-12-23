// The bindings of the steps that only turn pictures into others (PictureEffectsPass.cs).
layout(local_size_x = 8, local_size_y = 8) in;
layout(set = 0, binding = 0) uniform sampler2D u_A;
layout(set = 0, binding = 1) uniform sampler2D u_B;
layout(set = 0, binding = 2) uniform sampler2D u_Depth;
layout(set = 0, binding = 3, rgba16f) uniform image2D u_To;
#define VIEW 4
#include "view.glsl"
layout(push_constant) uniform Push { vec4 how; } pc;

ivec2 At() { return ivec2(gl_GlobalInvocationID.xy); }
bool Outside() { return any(greaterThanEqual(At(), imageSize(u_To))); }
vec2 Uv() { return (vec2(At()) + 0.5) / vec2(imageSize(u_To)); }
float Bright(vec3 c) { return max(c.r, max(c.g, c.b)); }
