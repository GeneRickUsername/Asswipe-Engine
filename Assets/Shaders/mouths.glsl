// Wormholes near the camera, for rays that aren't seen (MouthTable.cs). Each only gets one kink: light that passes a mouth is turned where it is
// closest, all at once, and light that goes in comes out of the other mouth turned by all that it went around. wormhole_view.frag
// follows light more closely, for the picture. Declare MOUTHS (a set 0 binding) before this.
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
    vec4 skyUp, skyLevel, skyDown; // its sky
    Lamp lamps[MOUTH_LAMPS];
};
struct MouthSet {
    vec4 count;     // x how many mouths there are, y the least turn that is worth another ray (radians)
    vec4 lens;      // as in wormhole.glsl
    vec4 behind;    // x how many radii behind a mouth things are bent in full
    vec4 past[MOUTH_TURNS / 4], through[MOUTH_TURNS / 4]; // WormholeBend.cs
    Mouth mouths[MOUTH_MOST];
};
layout(std430, set = 0, binding = MOUTHS) readonly buffer MouthSets { MouthSet u_Mouths[]; };

// Where a ray goes on after a mouth. `over`: which mouth's other side it is on, -1 when it is still on this one.
struct Kink { vec3 from, dir; int over; float kept; };

vec3 MouthTurn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

float MouthRead(uint set, bool through, float share) {
    float at = (1.0 - sqrt(clamp(1.0 - share, 0.0, 1.0))) * float(MOUTH_TURNS - 1);
    int low = min(int(at), MOUTH_TURNS - 2), high = low + 1;
    float a = through ? u_Mouths[set].through[low >> 2][low & 3] : u_Mouths[set].past[low >> 2][low & 3];
    float b = through ? u_Mouths[set].through[high >> 2][high & 3] : u_Mouths[set].past[high >> 2][high & 3];
    return mix(a, b, at - float(low));
}

// Whether a ray that would go straight on for `reach` meets a mouth before that, and where it goes from there.
bool MouthKink(uint set, vec3 from, vec3 dir, float reach, out Kink kink) {
    int found = -1;
    float nearest = reach;
    for (int i = 0; i < int(u_Mouths[set].count.x); i++) {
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

// The sky on the other side of a mouth.
vec3 MouthSky(uint set, int over, vec3 dir) {
    return dir.y > 0.0 ? mix(u_Mouths[set].mouths[over].skyLevel.rgb, u_Mouths[set].mouths[over].skyUp.rgb, sqrt(dir.y)) : u_Mouths[set].mouths[over].skyDown.rgb;
}
