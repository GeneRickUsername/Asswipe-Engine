// The field that turns spilled patches into one skin. Included by puddle.vert/.frag, pool.vert/.frag and glob_check.comp.
// Every patch adds (1 - d^2/R^2)^2 up to its reach R, and the skin is where the sum crosses a set value.
// Asswipe.Client/Graphics/Globs/GlobField.cs is the same in C#; the fluid scenario checks that both agree.

const int NEAR = 12;

struct Puddle {
    vec4 centerReach;  // xyz centre on its surface, measured from a point near the camera, w how far its field reaches (m)
    vec4 color;        // linear RGBA, the fluids mixed by volume
    vec4 params;       // xy where it lies on its surface (m, for the noise), z roughness, w specular
    vec4 normalDepth;  // xyz away from the surface, w how deep its liquid is (m)
    vec4 along;        // xyz a direction along the surface, turning with it
    ivec4 near[3];     // the patches whose field meets its own, as steps from its own index; 0 ends the list
};

layout(std430, set = 0, binding = 0) readonly buffer PuddleBuffer {
    Puddle puddles[];
};

layout(push_constant) uniform PushConstants {
    mat4 viewProjection; // for places measured from the camera
    vec4 cameraPosition;
    vec4 skin; // x sum at the skin, y sum where it has risen to its full height, z how ragged the edge is, w rim height (m)
    vec4 look; // x lift off the surface (m), y murk per metre of depth, z how alike two surfaces face (cosine) and
               // w how far apart in height they are (m) to share one level
} pc;

struct Field {
    float total; // sum of every patch's share
    float level; // how high the liquid stands over the patch's surface (m)
    bool mine;   // no other patch of this surface has a larger share: this one draws the point
    vec4 color;
};

float share(vec3 away, float reach) {
    float k = max(0.0, 1.0 - dot(away, away) / (reach * reach));
    return k * k;
}

int nearStep(uint i, int n) { return puddles[i].near[n >> 2][n & 3]; }

bool sameSurface(uint i, uint j) {
    vec3 n = puddles[i].normalDepth.xyz;
    return dot(n, puddles[j].normalDepth.xyz) >= pc.look.z
        && abs(dot(puddles[j].centerReach.xyz - puddles[i].centerReach.xyz, n)) <= pc.look.w;
}

// The field at a point on the surface of patch i.
Field fieldAt(uint i, vec3 p) {
    vec4 me = puddles[i].centerReach;
    vec3 n = puddles[i].normalDepth.xyz;
    float own = share(p - me.xyz, me.w);
    float even = own;
    Field f;
    f.total = own;
    f.level = own * puddles[i].normalDepth.w;
    f.mine = own > 0.0;
    f.color = own * puddles[i].color;
    for (int k = 0; k < NEAR; k++) {
        int away = nearStep(i, k);
        if (away == 0) break;
        uint j = uint(int(i) + away);
        vec4 other = puddles[j].centerReach;
        vec3 d = p - other.xyz;
        bool same = sameSurface(i, j);
        // Patches of one surface at slightly different heights still meet edge to edge.
        if (same) d -= n * dot(d, n);
        float w = share(d, other.w);
        if (w <= 0.0) continue;
        f.total += w;
        f.color += w * puddles[j].color;
        if (!same) continue;
        even += w;
        f.level += w * (puddles[j].normalDepth.w + dot(other.xyz - me.xyz, n));
        if (w > own || (w == own && away < 0)) f.mine = false;
    }
    f.level = even > 0.0 ? f.level / even : 0.0;
    f.color = f.total > 0.0 ? f.color / f.total : vec4(0.0);
    return f;
}

// How far the skin has risen (0..1): a rounded rim, then flat.
float rise(float total) {
    float s = clamp((total - pc.skin.x) / (pc.skin.y - pc.skin.x), 0.0, 1.0);
    return sqrt(max(0.0, 1.0 - (1.0 - s) * (1.0 - s)));
}
