#version 460
#extension GL_GOOGLE_include_directive : require
#include "wormhole.glsl"

// Fills the near mouth with what is behind the far one, and all of the picture that nothing stands in from inside the throat. A ray
// that meets a mouth goes into the throat, around the ball that lies across it (WormholeThroat.cs has the same rule for shots), and
// out of the matching point of the other mouth. Without a throat that is a bounce off the sphere (Wormhole.cs). Toward the rim light
// gets bent further than that, as it is around a real one. The throat's floor is dark glass, so whoever looks far enough to the side
// sees both worlds again and again.
layout(set = 0, binding = 4) uniform sampler2D u_Smooth;
layout(set = 0, binding = 5) uniform sampler2D u_Exact;
layout(set = 0, binding = 6) uniform sampler2D u_SceneDepth;

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color;

const float PI = 3.14159265;
const int STEPS = 40;

// Where in the atlas a direction from a capture point is seen.
vec2 Place(int views, vec3 way) {
    int face = FaceOf(way);
    vec4 clip = holes[pc.at.x].views[views].toFace[face] * vec4(way, 1.0);
    float size = holes[pc.at.x].views[0].capture.w;
    vec2 pixel = clamp((clip.xy / clip.w * 0.5 + 0.5) * size, vec2(0.5), vec2(size - 0.5));
    return pixel + vec2(face % 3, face / 3 + views * 2) * size;
}

vec3 Color(int views, vec3 way) { return textureLod(u_Smooth, Place(views, way) / vec2(textureSize(u_Smooth, 0)), 0.0).rgb; }

// The views know how far everything is from where they were taken: walk along the ray to where it is that far from there.
vec3 March(int views, vec3 from, vec3 onward) {
    float along = dot(from, onward), square = dot(from, from);
    vec3 seen = onward;
    for (int i = 0; i < 8; i++) {
        float reach = texelFetch(u_Exact, ivec2(Place(views, seen)), 0).a;
        seen = from + onward * max(0.0, sqrt(max(along * along - square + reach * reach, 0.0)) - along);
    }
    return Color(views, seen);
}

// To the right, up and deep in the throat, for a spot on its ball.
vec3 Flat(vec3 on, float depth, float radius, float sunk) {
    float around = atan(on.x, on.z) - PI * 0.5;
    if (around < -PI) around += 2.0 * PI;
    return vec3(around * radius, max(asin(clamp(on.y, -1.0, 1.0)) + sunk, 0.0) * radius, depth);
}

// A line around the ball bounces off the floor. Each bounce is the one before it, turned about the ball's axis.
struct Bounces {
    float first, each; // how far around until the first time it meets the floor, and from each time to the next
    float onward;      // how far each turns it
};

Bounces BouncesOf(vec3 on, vec3 along, float sunk) {
    float ground = -sin(sunk), high = length(vec2(on.y, along.y));
    if (high < 1e-5 || high < -ground) return Bounces(1e9, 1e9, 0.0); // flatter than the floor is deep
    float half1 = acos(clamp(ground / high, -1.0, 1.0));
    float around = 2.0 * atan(sin(half1), cos(half1) * sqrt(max(1.0 - high * high, 0.0)));
    return Bounces(max(atan(along.y, on.y) + half1, 0.0), 2.0 * half1, cross(on, along).y < 0.0 ? -around : around);
}

// Moves a spot and its direction on by an angle.
void Go(inout vec3 on, inout vec3 along, Bounces floor1, float angle) {
    float turn = 0.0;
    if (angle > floor1.first) {
        float over = angle - floor1.first, times = floor(over / floor1.each);
        angle = over - (times + 1.0) * floor1.each + floor1.first;
        turn = (times + 1.0) * floor1.onward;
    }
    vec3 to = on * cos(angle) + along * sin(angle), next = along * cos(angle) - on * sin(angle);
    float c = cos(turn), s = sin(turn);
    on = vec3(to.x * c + to.z * s, to.y, to.z * c - to.x * s);
    along = vec3(next.x * c + next.z * s, next.y, next.z * c - next.x * s);
}

void main() {
    vec4 throat = holes[pc.at.x].throat, eye = holes[pc.at.x].eye;
    bool inside = throat.y > 0.5;
    vec2 at = inUV * 2.0 - 1.0;
    vec3 forward = holes[pc.at.x].forward.xyz;
    vec3 way = normalize(forward + holes[pc.at.x].right.xyz * at.x - holes[pc.at.x].up.xyz * at.y);
    vec3 middle = holes[pc.at.x].near.xyz;
    float radius = holes[pc.at.x].near.w, sunk = holes[pc.at.x].floorShine.y;
    float depth = texelFetch(u_SceneDepth, ivec2(gl_FragCoord.xy), 0).r;

    // Where the ray is on the ball, which way it goes around it, and how much of it goes in.
    vec3 on, around;
    float inward, deep = 0.0;
    if (inside) {
        if (depth > 0.0) discard;
        vec3 local = vec3(way.x * eye.w, way.y, way.z * eye.w);
        float turn = eye.x / radius + PI * 0.5, high = clamp(eye.y / radius - sunk, -sunk, 1.55);
        on = vec3(sin(turn) * cos(high), sin(high), cos(turn) * cos(high));
        around = vec3(cos(turn), 0.0, -sin(turn)) * local.x + vec3(-sin(turn) * sin(high), cos(high), -cos(turn) * sin(high)) * local.y;
        inward = -local.z;
        deep = eye.z;
    } else {
        float toward = dot(middle, way), under = radius * radius - dot(middle, middle) + toward * toward;
        if (toward <= 0.0 || under < 0.0) discard;
        float distance = toward - sqrt(under);
        float near = holes[pc.at.x].forward.w, far = holes[pc.at.x].right.w;
        if (depth > 0.0 && near * far / (depth * (far - near) + near) < distance * dot(way, forward)) discard;
        vec4 undo = vec4(-holes[pc.at.x].nearFacing.xyz, holes[pc.at.x].nearFacing.w);
        on = Turn(undo, (way * distance - middle) / radius);
        vec3 local = Turn(undo, way);
        inward = -dot(local, on);
        around = local + on * inward;
    }
    float off = length(around); // 0 straight in, 1 at the rim
    vec3 along = off > 1e-5 ? around / off : vec3(0.0, 1.0, 0.0);

    float exposure = holes[pc.at.x].up.w, kept = 1.0;
    vec3 glow = vec3(0.0);
    bool leavesFar = inward >= 0.0;
    if (throat.x > 0.0) {
        float straight = max(leavesFar ? throat.x - deep : deep, 0.0) / max(abs(inward), 1e-4); // how far it is to the end
        float turned = straight * off / radius;
        // The ground outside may lie a little under the floor.
        if (on.y < -sin(sunk)) {
            on = vec3(normalize(on.xz + vec2(0.0, 1e-6)) * cos(sunk), -sin(sunk)).xzy;
            along = normalize(along - on * dot(along, on));
        }
        Bounces floor1 = BouncesOf(on, along, sunk);

        // Someone on the way there, seen from outside.
        if (!inside && throat.z > 0.5) {
            float length1 = min(straight, throat.x + PI * radius);
            for (int i = 1; i <= STEPS; i++) {
                float gone = length1 * float(i) / float(STEPS), angle = gone * off / radius;
                vec3 spot = on, next = along;
                Go(spot, next, floor1, angle);
                vec3 there = Flat(spot, inward * gone, radius, sunk) - eye.xyz;
                there = vec3(there.x * eye.w, there.y, -there.z * eye.w);
                float reach = texelFetch(u_Exact, ivec2(Place(1, there)), 0).a, past = length(there) - reach;
                if (past > 0.0 && past < 0.5) {
                    out_Color = vec4(Color(1, there), 1.0);
                    return;
                }
            }
        }

        // The floor lies where the floors outside meet the mouths, and gives back what meets it.
        float first = floor1.first;
        if (off > 1e-5 && turned > first) {
            float met = deep + inward * first * radius / off, apart = holes[pc.at.x].floorLook.w;
            float line = abs(fract(met / apart + 0.5) - 0.5) * apart, far1 = first * radius / off;
            glow = holes[pc.at.x].floorLook.rgb * (0.12 + exp(-line * line * 900.0 / (1.0 + far1 * far1 * 0.2))) * exposure;
            kept = pow(holes[pc.at.x].floorShine.x, 1.0 + min(floor((turned - first) / floor1.each), 40.0));
        }
        kept *= exp(-max(turned - throat.w, 0.0) * 0.4);
        turned = min(turned, 400.0);
        Go(on, along, floor1, turned);
    }
    vec3 onward = on * abs(inward) + along * off;
    if (!inside && off > 1e-4) {
        float more = holes[pc.at.x].far.w * off / sqrt(max(1.0 - off * off, 1e-3));
        more = min(more, max(acos(clamp(dot(onward, on), -1.0, 1.0)) * -1.0 + 1.55, 0.0)); // but never into the sphere again
        vec3 axis = normalize(cross(on, onward));
        onward = onward * cos(more) + cross(axis, onward) * sin(more) + axis * dot(axis, onward) * (1.0 - cos(more));
    }

    vec3 seen;
    if (leavesFar) {
        on.z = -on.z;
        onward.z = -onward.z;
        seen = March(0, holes[pc.at.x].far.xyz + Turn(holes[pc.at.x].farFacing, on) * radius, normalize(Turn(holes[pc.at.x].farFacing, onward)));
    } else seen = March(1, holes[pc.at.x].nearFrom.xyz + Turn(holes[pc.at.x].nearFacing, on) * radius, normalize(Turn(holes[pc.at.x].nearFacing, onward)));
    out_Color = vec4(seen * kept + glow, 1.0);
}
