// Shared by the 4D Curved-Space TLAS Wormhole pass (WormholePass.cs & wormhole_view.frag).
// Zero cubemaps: rays integrate exact 4D Morris-Thorne geodesics and intersect the live Vulkan TLAS (u_Scene).

struct FarLight {
    vec4 place;     // xyz world position (or ignored for directional), w: 0 directional, 1 point, 2 spot
    vec4 direction; // xyz light direction, w: range
    vec4 color;     // rgb intensity-multiplied color, w: unused
    vec4 cone;      // x: inner cos, y: outer cos
};

struct SideLighting {
    vec4 skyUp;     // rgb sky zenith, w: active light count
    vec4 skyLevel;  // rgb sky horizon, w: glassPasses
    vec4 skyDown;   // rgb sky nadir, w: ProbeSide index
    vec4 ambient;   // rgb ambient fallback, w: 1 when TLAS is valid
    vec4 skyAxis;   // xyz planet radial up unit vector (aligns horizon at any latitude/equator), w: unused
    FarLight lights[16];
};

struct Hole {
    SideLighting sides[2]; // 0 = Far universe, 1 = Near universe (and throat uses throatAmbient)
    vec4 nearCenter;       // xyz Near mouth world center, w: mouth radius a
    vec4 farCenter;        // xyz Far mouth world center, w: lensBehind (foreground bend fade in radii)
    vec4 throatCenter;     // xyz Throat local-origin world center, w: sunk angle (radians)
    vec4 nearFacing;       // xyzw quaternion Near.Facing
    vec4 farFacing;        // xyzw quaternion Far.Facing
    vec4 cameraWorld;      // xyz Camera world position (in mouth/throat space), w: hasThroat (1/0)
    vec4 forward;          // xyz Camera forward (in mouth/throat space), w: camera near plane
    vec4 right;            // xyz Camera right * tan(fovY/2) * aspect, w: camera far plane
    vec4 up;               // xyz Camera up * tan(fovY/2), w: exposure
    vec4 throat;           // x: throat length L (0 = none), y: inside throat (1/0), z: throat ambient scale, w: flipped (+1 / -1)
    vec4 eye;              // xyz camera ThroatPlace (side, up, depth) when inside throat, w: throatAmbient.r (packed fallback)
    vec4 lens;             // x: bend (4D flare multiplier), y: lensFall, z: lensRadii, w: fadeAfter (radians)
    vec4 throatAmbient;    // rgb throat ambient light, w: unused
};

layout(std430, set = 0, binding = 7) readonly buffer Holes { Hole holes[]; };
layout(push_constant) uniform Push { ivec4 at; } pc; // x: frame slot in Holes[]

const float SKY = 60000.0;

vec3 Turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }
vec3 TurnInv(vec4 q, vec3 v) { vec4 iq = vec4(-q.xyz, q.w); return Turn(iq, v); }
