// Wormholes near the camera, for rays that aren't seen (MouthTable.cs). Each only gets one kink: light that passes a mouth is turned where it is
// closest, all at once, and light that goes in comes out of the other mouth turned by all that it went around. wormhole_view.frag
// follows light more closely, for the picture. Declare MOUTHS (a set 0 binding) before this.
// After those near the camera comes the one that is seen through (WormholePass.cs), from both of its sides: first the way the camera looks.
const int MOUTH_MOST = 4, MOUTH_LAMPS = 16, MOUTH_TURNS = 32; // MouthTable.cs, WormholeBend.cs

struct Lamp {
    vec4 position;  // xyz, w type (0 directional, 1 point, 2 spot)
    vec4 direction; // xyz forward, w range
    vec4 color;     // rgb, a intensity
    vec4 params;    // x cos inner, y cos outer
};
struct Mouth {
    vec4 near;      // xyz the mouth on the camera's side, w its radius
    vec4 far;       // xyz the other one, w how long the throat between them is
    vec4 nearFacing, farFacing;
    vec4 ambient;   // rgb what lights the other side from everywhere, w how many lamps there are
    vec4 skyUp, skyLevel, skyDown, skyAxis; // its sky, skyUp.w which side of a wormhole it is for the probes (ProbeLightOn), skyAxis.xyz planet radial up
    Lamp lamps[MOUTH_LAMPS];
};
struct MouthSet {
    vec4 count;     // x how many mouths there are, y the least turn that is worth another ray (radians), z 1 when one is seen through
    vec4 lens;      // as in wormhole.glsl
    vec4 behind;    // x how many radii behind a mouth things are bent in full, y how many radii from a mouth lamps behind it still shine
    vec4 past[MOUTH_TURNS / 4], through[MOUTH_TURNS / 4]; // WormholeBend.cs
    Mouth mouths[MOUTH_MOST + 2];
};
layout(std430, set = 0, binding = MOUTHS) readonly buffer MouthSets { MouthSet u_Mouths[]; };

// Where a ray goes on after a mouth. `over`: which mouth's other side it is on, -1 when it is still on this one.
struct Kink { vec3 from, dir; int over; float kept; };

vec3 MouthTurn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

float MouthReadAt(uint set, bool through, float at) {
    at *= float(MOUTH_TURNS - 1);
    int low = min(int(at), MOUTH_TURNS - 2), high = low + 1;
    float a = through ? u_Mouths[set].through[low >> 2][low & 3] : u_Mouths[set].past[low >> 2][low & 3];
    float b = through ? u_Mouths[set].through[high >> 2][high & 3] : u_Mouths[set].past[high >> 2][high & 3];
    return mix(a, b, at - float(low));
}
float MouthRead(uint set, bool through, float share) { return MouthReadAt(set, through, 1.0 - sqrt(clamp(1.0 - share, 0.0, 1.0))); }

// Which mouths there are on a side of a wormhole (as for ProbeLightOn): x the first, y how many.
ivec2 MouthsOn(uint set, int side) {
    float countX = u_Mouths[set].count.x;
    float hasSeen = u_Mouths[set].count.z;
    if (side == 1) return ivec2(0, int(countX));
    return side < 2 || hasSeen < 0.5 ? ivec2(0) : ivec2(MOUTH_MOST + 3 - side, 1);
}

// Whether a ray that would go straight on for `reach` meets one of those mouths before that, and where it goes from there.
bool MouthKink(uint set, ivec2 which, vec3 from, vec3 dir, float reach, out Kink kink) {
    int found = -1;
    float nearest = reach;
    for (int i = which.x; i < which.x + which.y; i++) {
        vec4 near = u_Mouths[set].mouths[i].near;
        vec3 middle = near.xyz - from;
        float toward = dot(middle, dir), square = dot(middle, middle) - toward * toward, most = near.w * max(u_Mouths[set].lens.z, 1.0);
        if (toward <= 0.0 || square >= most * most || dot(middle, middle) <= near.w * near.w) continue;
        float at = toward - sqrt(max(near.w * near.w - square, 0.0));
        if (at < nearest) { nearest = at; found = i; }
    }
    if (found < 0) return false;

    vec4 near = u_Mouths[set].mouths[found].near, far = u_Mouths[set].mouths[found].far, lens = u_Mouths[set].lens;
    vec3 middle = near.xyz - from, off = dir * nearest - middle;
    float past = length(off) / near.w;
    if (past > 1.0) {
        float much = lens.x * (1.0 - smoothstep(0.5, 1.0, past / lens.z)) * smoothstep(0.0, 1.0, (reach - nearest) / max(near.w * u_Mouths[set].behind.x, 1e-4));
        float turn = much * MouthRead(set, false, 1.0 / past);
        vec3 axis = cross(dir, middle);
        if (turn < u_Mouths[set].count.y || dot(axis, axis) < 1e-12) return false;
        axis = normalize(axis);
        float c = cos(turn), s = sin(turn);
        // Both stand upright on the axis.
        kink = Kink(near.xyz + off * c + cross(axis, off) * s, dir * c + cross(axis, dir) * s, -1, 1.0);
        return true;
    }
    vec4 facing = u_Mouths[set].mouths[found].nearFacing, undo = vec4(-facing.xyz, facing.w), farFacing = u_Mouths[set].mouths[found].farFacing;
    vec3 on = normalize(MouthTurn(undo, off)), local = MouthTurn(undo, dir);
    float inward = max(-dot(local, on), 1e-4);
    vec3 around = local + on * inward;
    float aside = min(length(around), 0.99999);
    vec3 along = aside > 1e-5 ? around / aside : vec3(0.0);
    float turn = lens.x * MouthRead(set, true, aside) + far.w / inward * aside / near.w;
    float c = cos(min(turn, 400.0)), s = sin(min(turn, 400.0));
    vec3 there = aside > 1e-5 ? on * c + along * s : on, onward = there * inward + (along * c - on * s) * aside;
    // A mouth mirrors, and that is turned back from front to back.
    there.z = -there.z;
    onward.z = -onward.z;
    kink = Kink(far.xyz + MouthTurn(farFacing, there) * near.w, normalize(MouthTurn(farFacing, onward)), found, exp(-max(turn - lens.w, 0.0) * 0.4));
    return true;
}

// The sky on the other side of a mouth, aligned to the far planet's radial up vector.
vec3 MouthSky(uint set, int over, vec3 dir) {
    vec3 axis = u_Mouths[set].mouths[over].skyAxis.xyz;
    float elev = dot(dir, dot(axis, axis) > 1e-4 ? normalize(axis) : vec3(0.0, 1.0, 0.0));
    float above = smoothstep(-0.03, 0.03, elev);
    vec3 upper = mix(u_Mouths[set].mouths[over].skyLevel.rgb, u_Mouths[set].mouths[over].skyUp.rgb, sqrt(max(elev, 0.0)));
    return mix(u_Mouths[set].mouths[over].skyDown.rgb, upper, above);
}

// The straight light of a lamp or sun on the other side of a mouth, as it gets to a place on this side.
struct Shine {
    vec3 way;      // toward where it comes out of the mouth
    float far;     // how far off that is
    vec3 from;     // where it went into the other mouth
    vec3 back;     // from there toward the lamp
    float farBack; // how far off that is
    vec3 light;    // irradiance / pi on what faces it, if nothing is in the way on either side
};

float RangeFalloff(float dist, float range); // whoever includes this has it

// How far around the mouth's middle light goes in all, from a place to a lamp. `at`: how far off the middle it meets the mouth, as MouthReadAt
// counts it. `near`, `far`: the mouth's radius against how far off the place and the lamp are.
float MouthSwept(uint set, float at, float near, float far, float throat) {
    float off = 1.0 - (1.0 - at) * (1.0 - at);
    return 2.0 * asin(off) - asin(off * near) - asin(off * far) + u_Mouths[set].lens.x * MouthReadAt(set, true, at) + throat * off / sqrt(1.0 - off * off);
}

// Everything is round about the line between the mouth's middle and the lamp, so there is one way for light to take that isn't once more
// around the mouth. False when what arrives isn't worth looking at.
bool MouthShine(uint set, int mouth, int lamp, vec3 p, out Shine shine) {
    vec4 near = u_Mouths[set].mouths[mouth].near, far = u_Mouths[set].mouths[mouth].far, facing = u_Mouths[set].mouths[mouth].nearFacing, farFacing = u_Mouths[set].mouths[mouth].farFacing;
    Lamp light = u_Mouths[set].mouths[mouth].lamps[lamp];
    vec3 off = p - near.xyz;
    float away = length(off), reach = near.w * u_Mouths[set].behind.y;
    if (away >= reach || away <= near.w) return false;
    bool sun = light.position.w < 0.5;
    vec3 there = sun ? -light.direction.xyz : light.position.xyz - far.xyz;
    float beyond = max(length(there), 1e-4);
    if (!sun && (beyond <= near.w || away + beyond - 2.0 * near.w >= light.direction.w)) return false;
    // Both as the near mouth sees them. It mirrors, which is turned back from front to back.
    vec3 here = MouthTurn(vec4(-facing.xyz, facing.w), off / away), goal = MouthTurn(vec4(-farFacing.xyz, farFacing.w), there / beyond);
    goal.z = -goal.z;
    float along = dot(here, goal), angle = acos(clamp(along, -1.0, 1.0)), nearShare = near.w / away, farShare = sun ? 0.0 : near.w / beyond, throat = far.w / near.w;
    vec3 aside = goal - here * along;
    if (dot(aside, aside) < 1e-10) aside = cross(here, abs(here.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0));
    aside = normalize(aside);

    // The further off the middle, the further around.
    const float LAST = 0.99, STEP = 1.0 / float(MOUTH_TURNS - 1);
    float low = 0.0, high = LAST, under = 0.0, over = MouthSwept(set, LAST, nearShare, farShare, throat);
    if (over <= angle) return false;
    for (int i = 0; i < 7; i++) {
        float middle = (low + high) * 0.5, swept = MouthSwept(set, middle, nearShare, farShare, throat);
        if (swept < angle) { low = middle; under = swept; } else { high = middle; over = swept; }
    }
    float at = mix(low, high, (angle - under) / max(over - under, 1e-6)), offset = 1.0 - (1.0 - at) * (1.0 - at);
    // How thin that spreads it. Over as much of the table as makes it change evenly.
    float a = max(at - STEP, 0.0), b = min(at + STEP, LAST);
    float grows = (MouthSwept(set, b, nearShare, farShare, throat) - MouthSwept(set, a, nearShare, farShare, throat)) / ((b - a) * (2.0 - a - b));
    float inward = sqrt(1.0 - offset * offset), steep = sqrt(1.0 - offset * offset * nearShare * nearShare), steepFar = sqrt(1.0 - offset * offset * farShare * farShare);
    // Behind the mouth, light from all around it meets in one line. A real lamp isn't a point, so that isn't endlessly bright.
    float spread = (angle < 0.01 ? 1.0 / grows : offset / max(sin(angle), 0.05)) / (grows * steep * steepFar);

    float enter = asin(offset) - asin(offset * nearShare), leave = enter + u_Mouths[set].lens.x * MouthReadAt(set, true, at) + throat * offset / inward;
    vec3 on = here * cos(leave) + aside * sin(leave), round = aside * cos(leave) - here * sin(leave), onward = on * inward + round * offset;
    on.z = -on.z;
    onward.z = -onward.z;
    shine.way = MouthTurn(facing, aside * (offset * nearShare) - here * steep);
    shine.far = max(away * steep - near.w * inward, 0.0);
    shine.from = far.xyz + MouthTurn(farFacing, on) * near.w;
    shine.back = normalize(MouthTurn(farFacing, onward));
    shine.farBack = sun ? 10000.0 : max(beyond * steepFar - near.w * inward, 0.0);
    float strength;
    if (sun) strength = min(spread * nearShare * nearShare, 1.0);
    else {
        // As a lamp that seems that far off.
        strength = RangeFalloff(max(away * beyond / (near.w * sqrt(max(spread, 1e-8))), shine.far + shine.farBack), light.direction.w);
        if (light.position.w > 1.5) strength *= clamp((dot(-shine.back, normalize(light.direction.xyz)) - light.params.y) / max(light.params.x - light.params.y, 1e-4), 0.0, 1.0);
    }
    strength *= 1.0 - smoothstep(0.5, 1.0, away / reach);
    shine.light = light.color.rgb * light.color.a * strength;
    return max(shine.light.r, max(shine.light.g, shine.light.b)) > 1e-3;
}
