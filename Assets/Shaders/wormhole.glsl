// Shared by the wormhole shaders. As in WormholePass.cs. Everything but `capture` is measured from the point the six views were
// taken from, or from the camera, so that it stays exact far from the origin.
struct FarLight {
    vec4 place;     // xyz from the capture point, w 0 directional, 1 point, 2 spot
    vec4 direction; // xyz the way it shines, w range
    vec4 color;     // rgb with its strength
    vec4 cone;      // cosines of the inner and outer angle
};
// Six views from one point.
struct Views {
    mat4 toFace[6];
    mat4 fromFace[6];
    vec4 capture;   // xyz in the world, w pixels along one view
    vec4 skyUp, skyLevel, skyDown; // rgb, skyUp.w lights
    vec4 ambient;   // rgb, w 1 when the ray scene can be used
    FarLight lights[16];
};
struct Hole {
    Views views[2]; // around the far mouth, and around the near one (from inside the throat) or in the throat (from outside)
    vec4 near;      // xyz the near mouth from the camera, w its radius
    vec4 nearFacing, farFacing;
    vec4 far;       // xyz the far mouth from the first capture point, w how much the rim bends light (radians)
    vec4 nearFrom;  // xyz the near mouth from the second capture point
    vec4 forward, right, up; // of the camera, right and up as long as half the picture is wide and high at 1 m; w near and far plane, exposure
    vec4 throat;    // its length, 0 none; 1 when the camera is in it; 1 when someone is and it has views; radians until light fades
    vec4 eye;       // the camera in the throat, else its second capture point: to the right, up, deep (WormholeThroat.cs); w -1 when seen from its back
    vec4 floorLook; // rgb glow of its lines, w how far apart they are
    vec4 floorShine;// x what the floor gives back, y how far under the ball's equator it is (radians)
};
layout(std430, set = 0, binding = 7) readonly buffer Holes { Hole holes[]; };
layout(push_constant) uniform Push { ivec4 at; } pc; // x which of holes

const float SKY = 60000.0;

vec3 Turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

// Which view a direction from the capture point is in. The order in which WormholePass takes them.
int FaceOf(vec3 d) {
    vec3 a = abs(d);
    if (a.x >= a.y && a.x >= a.z) return d.x > 0.0 ? 0 : 1;
    if (a.y >= a.z) return d.y > 0.0 ? 2 : 3;
    return d.z > 0.0 ? 4 : 5;
}
