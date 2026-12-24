#version 460
#extension GL_GOOGLE_include_directive : require
#include "wormhole.glsl"

// Shows how a wormhole bends light. Around a mouth, space gets longer toward the middle than it looks: at r from the middle of a mouth of
// radius R, a step inward is 1 / sqrt(1 - (R / r)^fall) times as long. Light that goes straight there comes out turned, the more so the
// closer it passes. What passes outside the mouth shows its own world, bent, and right at the rim all the way around. What goes in runs
// around the ball that lies across the throat (WormholeThroat.cs has the same rule for shots), and out of the matching point of the other
// mouth, where it is bent once more. From inside the throat, both worlds are squeezed toward the sides, and light that goes all the
// way around shows whoever is there from behind.
layout(set = 0, binding = 4) uniform sampler2D u_Smooth;
layout(set = 0, binding = 5) uniform sampler2D u_Exact;
layout(set = 0, binding = 6) uniform sampler2D u_SceneDepth;
layout(set = 0, binding = 8) uniform sampler2D u_Before;

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color;

const float PI = 3.14159265;
const float FOREVER = 1e9;
const int FAR = 0, NEAR = 1, THROAT = 2;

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
vec3 March(int views, vec3 from, vec3 onward, out float gone) {
    float along = dot(from, onward), square = dot(from, from);
    vec3 seen = onward;
    gone = 0.0;
    for (int i = 0; i < 8; i++) {
        float reach = texelFetch(u_Exact, ivec2(Place(views, seen)), 0).a;
        gone = max(0.0, sqrt(max(along * along - square + reach * reach, 0.0)) - along);
        seen = from + onward * gone;
    }
    return seen;
}

// How far around the middle of a mouth light gets turned more than on a straight line (radians), on its way between two distances, given as
// radius / distance, the further one first. `past` is how near a straight line would pass, in radii.
float Extra(float past, float from, float to) {
    const int STEPS = 12;
    float fall = holes[pc.at.x].lens.y, sum = 0.0;
    bool outside = past >= 1.0;
    float a = asin(min(outside ? past * from : from, 1.0)), b = asin(min(outside ? past * to : to, 1.0));
    for (int i = 0; i < STEPS; i++) {
        // Closer together toward the mouth, where it changes the most.
        float s = (float(i) + 0.5) / float(STEPS), at = b - (b - a) * s * s, up = sin(at);
        float longer = 1.0 / sqrt(max(1.0 - pow(max(outside ? up / past : up, 0.0), fall), 1e-7)) - 1.0;
        sum += s * (outside ? longer : longer * past * cos(at) / sqrt(max(1.0 - past * past * up * up, 1e-7)));
    }
    return sum * 2.0 * (b - a) / float(STEPS);
}

vec3 Turned(vec3 v, vec3 axis, float angle) { return v * cos(angle) + cross(axis, v) * sin(angle) + axis * dot(axis, v) * (1.0 - cos(angle)); }

float SceneDepth(ivec2 pixel) {
    float depth = texelFetch(u_SceneDepth, pixel, 0).r, near = holes[pc.at.x].forward.w, far = holes[pc.at.x].right.w;
    return depth > 0.0 ? near * far / (depth * (far - near) + near) : FOREVER;
}

// Where the picture shows a direction from the camera, -1 to 1 across and down. Far outside for what is behind the camera.
vec2 InPicture(vec3 seen) {
    vec3 right = holes[pc.at.x].right.xyz, up = holes[pc.at.x].up.xyz;
    float deep = dot(seen, holes[pc.at.x].forward.xyz);
    return deep > 1e-4 * length(seen) ? vec2(dot(seen, right) / dot(right, right), -dot(seen, up) / dot(up, up)) / deep : vec2(9.0);
}

// How far what the camera sees that way is. The views have only a few dozen pixels when the mouth is small, each as wide as many of the
// picture's, and level ground far off is at very different distances in one of them. So the picture tells, wherever it shows the place.
float Distance(vec3 seen) {
    vec2 at = InPicture(seen);
    if (max(abs(at.x), abs(at.y)) >= 1.0) return texelFetch(u_Exact, ivec2(Place(NEAR, seen)), 0).a;
    float deep = SceneDepth(ivec2((at * 0.5 + 0.5) * vec2(textureSize(u_SceneDepth, 0))));
    return deep == FOREVER ? FOREVER : deep * length(seen) / dot(seen, holes[pc.at.x].forward.xyz);
}

// The near side from the camera: out of the picture itself where that shows it, since it is sharper and better lit.
vec3 Beside(vec3 seen) {
    vec2 at = InPicture(seen), edge = smoothstep(vec2(1.0), vec2(0.9), abs(at));
    vec3 color = Color(NEAR, seen);
    return edge.x * edge.y > 0.0 ? mix(color, textureLod(u_Before, at * 0.5 + 0.5, 0.0).rgb, edge.x * edge.y) : color;
}

// Light that passes the mouth by.
void Pass(vec3 way, vec3 middle, float radius, float scene) {
    float away = length(middle), toward = dot(way, middle), past = length(middle - way * toward);
    bool nears = toward > 0.0;
    float nearest = nears ? max(past, radius) : away;
    if (past < 1e-4 * away || nears && scene < toward) discard;
    vec4 lens = holes[pc.at.x].lens;
    float much = lens.x * (1.0 - smoothstep(0.5, 1.0, nearest / (radius * lens.z)));
    // The closer behind the middle something stands, the less it is bent. Else the ground beside the mouth would end in a hard line, with
    // straight ground before it and bent sky right behind it.
    if (nears) much *= smoothstep(0.0, 1.0, (scene - toward) / max(radius * holes[pc.at.x].far.w, 1e-4));
    if (much <= 0.0) discard;
    float before = nears ? much * Extra(past / radius, radius / away, radius / nearest) : 0.0, after = much * Extra(past / radius, 0.0, radius / nearest);
    if (before + after < 5e-4) discard;

    // Follow the light on from where it is nearest to the mouth, until it is behind what the camera sees there. It hasn't been bent in full
    // yet close by, so it is followed along its bend.
    const int STEPS = 28, HALVINGS = 7;
    const float LONGEST = 20000.0;
    vec3 axis = normalize(cross(way, middle)), from = way * max(toward, 0.0) - middle, start = holes[pc.at.x].nearFrom.xyz;
    #define ALONG(gone) (start + Turned(from + way * (gone), axis, before + after * (gone) / ((gone) + nearest)))
    vec3 seen = Turned(way, axis, before + after), covered = vec3(0.0);
    float last = 0.0, first = length(ALONG(0.0)) - Distance(ALONG(0.0));
    bool behind = first > 0.0, hit = behind && first < 0.25 * length(ALONG(0.0)); // it begins just under the ground, not behind someone
    if (hit) seen = ALONG(0.0);
    for (int i = 1; i <= STEPS && !hit; i++) {
        float gone = radius * 0.1 * pow(LONGEST / (radius * 0.1), float(i - 1) / float(STEPS - 1));
        vec3 there = ALONG(gone);
        bool now = length(there) > Distance(there);
        if (now && !behind) {
            float over = last, under = gone;
            for (int k = 0; k < HALVINGS; k++) {
                float between = (over + under) * 0.5;
                vec3 at = ALONG(between);
                if (length(at) > Distance(at)) under = between; else over = between;
            }
            vec3 at = ALONG(under);
            // Still far behind: it only went by behind something that stands nearer.
            hit = length(at) - Distance(at) < 0.1 * length(at) + 0.3;
            if (hit) seen = at;
            else if (covered == vec3(0.0)) covered = at;
        }
        behind = now;
        last = gone;
    }
    // Where it ends is hidden from the camera by what it went behind.
    if (!hit && behind && covered != vec3(0.0)) seen = covered;
    out_Color = vec4(Beside(seen), 1.0);
}

// To the right, up and deep in the throat, for a spot on its ball.
vec3 Flat(vec3 on, float depth, float radius, float sunk) {
    float around = atan(on.x, on.z) - PI * 0.5;
    if (around < -PI) around += 2.0 * PI;
    return vec3(around * radius, (asin(clamp(on.y, -1.0, 1.0)) + sunk) * radius, depth);
}

// Someone in the throat, on the way to its end.
bool Met(vec3 on, vec3 along, float off, float inward, float straight, float deep, float radius, bool inside) {
    const int STEPS = 48;
    vec4 throat = holes[pc.at.x].throat, eye = holes[pc.at.x].eye;
    int views = THROAT;
    float first = 0.0, last = min(straight, throat.x + PI * radius), aside = 0.0;
    if (inside) {
        // Straight ahead they are in the picture already. Whoever is met after going around is seen from the side the light comes from.
        if (off < 0.05) return false;
        first = PI * 0.8 * radius / off;
        last = min(straight, first + PI * 1.5 * radius / off);
        bool rightward = cross(on, along).y > 0.0;
        if (!rightward) views = THROAT + 1;
        aside = rightward ? -throat.w : throat.w;
    }
    if (first >= last) return false;
    for (int i = 1; i <= STEPS; i++) {
        float gone = mix(first, last, float(i) / float(STEPS)), angle = gone * off / radius;
        vec3 there = Flat(on * cos(angle) + along * sin(angle), deep + inward * gone, radius, throat.z) - eye.xyz;
        there.x -= aside;
        if (inside) there.x -= round(there.x / (2.0 * PI * radius)) * 2.0 * PI * radius;
        there = vec3(there.x * eye.w, there.y, -there.z * eye.w);
        float reach = texelFetch(u_Exact, ivec2(Place(views, there)), 0).a, past = length(there) - reach;
        if (past > 0.0 && past < 0.5) {
            out_Color = vec4(Color(views, there), 1.0);
            return true;
        }
    }
    return false;
}

void main() {
    vec4 throat = holes[pc.at.x].throat, eye = holes[pc.at.x].eye, lens = holes[pc.at.x].lens;
    bool inside = throat.y > 0.5;
    vec2 at = inUV * 2.0 - 1.0;
    vec3 forward = holes[pc.at.x].forward.xyz;
    vec3 way = normalize(forward + holes[pc.at.x].right.xyz * at.x - holes[pc.at.x].up.xyz * at.y);
    vec3 middle = holes[pc.at.x].near.xyz;
    float radius = holes[pc.at.x].near.w;
    float scene = SceneDepth(ivec2(gl_FragCoord.xy)) / dot(way, forward);

    // Where the ray is on the ball, which way it goes around it, and how much of it goes in.
    vec3 on, around;
    float inward, deep = 0.0;
    if (inside) {
        if (scene < SKY) discard;
        vec3 local = vec3(way.x * eye.w, way.y, way.z * eye.w);
        float turn = eye.x / radius + PI * 0.5, high = clamp(eye.y / radius - holes[pc.at.x].nearFrom.w, -1.55, 1.55);
        on = vec3(sin(turn) * cos(high), sin(high), cos(turn) * cos(high));
        around = vec3(cos(turn), 0.0, -sin(turn)) * local.x + vec3(-sin(turn) * sin(high), cos(high), -cos(turn) * sin(high)) * local.y;
        inward = -local.z;
        deep = eye.z;
    } else {
        float toward = dot(middle, way), under = radius * radius - dot(middle, middle) + toward * toward;
        if (toward <= 0.0 || under < 0.0) {
            Pass(way, middle, radius, scene);
            return;
        }
        float distance = toward - sqrt(under);
        if (scene < distance) discard;
        vec4 undo = vec4(-holes[pc.at.x].nearFacing.xyz, holes[pc.at.x].nearFacing.w);
        on = Turn(undo, (way * distance - middle) / radius);
        vec3 local = Turn(undo, way);
        inward = -dot(local, on);
        around = local + on * inward;
    }
    float off = min(length(around), 1.0); // 0 straight in, 1 at the rim
    vec3 along = off > 1e-5 ? around / off : normalize(cross(on, vec3(0.31, 0.2, 0.93)));

    bool leavesFar = inward >= 0.0;
    float turned = inside ? 0.0 : lens.x * Extra(min(off, 0.99999), radius / max(length(middle), radius), 1.0);
    if (throat.x > 0.0) {
        float straight = max(leavesFar ? throat.x - deep : deep, 0.0) / max(abs(inward), 1e-4); // how far it is to the end
        if (throat.z >= 0.0 && Met(on, along, off, inward, straight, deep, radius, inside)) return;
        turned += straight * off / radius;
    }
    float after = lens.x * Extra(min(off, 0.99999), 0.0, 1.0);
    float kept = exp(-max(turned + after - lens.w, 0.0) * 0.4);
    turned = min(turned, 400.0);

    vec3 mouth = leavesFar ? holes[pc.at.x].far.xyz : holes[pc.at.x].nearFrom.xyz, seen;
    vec4 facing = leavesFar ? holes[pc.at.x].farFacing : holes[pc.at.x].nearFacing;
    int views = leavesFar ? FAR : NEAR;
    float gone = FOREVER;
    for (int i = 0; i < 2; i++) {
        float angle = turned + after * gone / (gone + radius);
        vec3 there = on * cos(angle) + along * sin(angle), onward = there * abs(inward) + (along * cos(angle) - on * sin(angle)) * off;
        if (leavesFar) {
            there.z = -there.z;
            onward.z = -onward.z;
        }
        seen = March(views, mouth + Turn(facing, there) * radius, normalize(Turn(facing, onward)), gone);
    }
    out_Color = vec4(Color(views, seen) * kept, 1.0);
}
