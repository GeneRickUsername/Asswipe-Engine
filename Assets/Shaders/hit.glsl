// What a ray has hit (SceneHitTable.cs): its colour, which way it faces and how much it glows. Declare HIT_THINGS (a set 0 binding)
// before this and require GL_EXT_buffer_reference and GL_EXT_buffer_reference_uvec2.
layout(buffer_reference, std430, buffer_reference_align = 4) readonly buffer HitFloats { float v[]; };
layout(buffer_reference, std430, buffer_reference_align = 4) readonly buffer HitUints { uint v[]; };
layout(std430, set = 0, binding = HIT_THINGS) readonly buffer HitThings { uvec4 u_Things[]; };

// Floats of a vertex: Vertex.cs and GroundVertex.cs.
const uint HIT_VERTEX = 24u, HIT_VERTEX_NORMAL = 3u, HIT_VERTEX_COLOR = 8u, HIT_VERTEX_SLOT = 20u;
const uint HIT_GROUND = 9u, HIT_GROUND_CLIMATE = 6u;

struct Hit { vec3 color; float glow; vec3 normal; bool glass; float bend; };

vec3 HitVec(HitFloats from, uint at) { return vec3(from.v[at], from.v[at + 1u], from.v[at + 2u]); }

// The row of a triangle's material slot: rgb its colour, w how much it glows, or for glass, whose colour is what it lets through, minus how it bends light (glass.glsl).
vec4 HitSlot(HitFloats points, uvec4 rows, uint corner) {
    float along = clamp((points.v[corner * HIT_VERTEX + HIT_VERTEX_SLOT] + 0.5) / float(rows.w), 0.0, 1.0); // as gbuffer.vert
    return uintBitsToFloat(u_Things[rows.z + min(uint(along * float(rows.w)), rows.w - 1u)]);
}

// Whether a triangle is glass, and its colour.
bool HitGlass(uint thing, uint triangle, out vec3 color) {
    color = vec3(1.0);
    uvec4 at = u_Things[thing * 4u], rows = u_Things[thing * 4u + 1u];
    if (rows.w == 0u || u_Things[thing * 4u + 3u].x == 1u) return false;
    vec4 row = HitSlot(HitFloats(at.xy), rows, HitUints(at.zw).v[triangle * 3u]);
    color = row.rgb;
    return row.a < 0.0;
}

// `toObject` is the ray query's world to object matrix. The normal comes back toward where the ray came from.
Hit HitOf(uint thing, uint triangle, vec2 bary, mat4x3 toObject, vec3 dir) {
    uvec4 at = u_Things[thing * 4u], more = u_Things[thing * 4u + 1u];
    vec4 look = uintBitsToFloat(u_Things[thing * 4u + 2u]);
    uvec4 kind = u_Things[thing * 4u + 3u];
    Hit hit = Hit(look.rgb, look.a, -dir, false, 1.0);
    if (at.x == 0u && at.y == 0u) return hit;
    HitFloats points = HitFloats(at.xy);
    HitUints triangles = HitUints(at.zw);
    uvec3 corner = uvec3(triangles.v[triangle * 3u], triangles.v[triangle * 3u + 1u], triangles.v[triangle * 3u + 2u]);
    vec3 w = vec3(1.0 - bary.x - bary.y, bary);
    bool ground = kind.x == 1u;
    uint size = ground ? HIT_GROUND : HIT_VERTEX;
    vec3 n;
    if (more.x != 0u || more.y != 0u) { // a body in a pose
        HitFloats posed = HitFloats(more.xy);
        vec3 a = HitVec(posed, corner.x * 3u);
        n = cross(HitVec(posed, corner.y * 3u) - a, HitVec(posed, corner.z * 3u) - a);
    } else n = HitVec(points, corner.x * size + HIT_VERTEX_NORMAL) * w.x + HitVec(points, corner.y * size + HIT_VERTEX_NORMAL) * w.y + HitVec(points, corner.z * size + HIT_VERTEX_NORMAL) * w.z;
    n = n * mat3(toObject);
    float length2 = dot(n, n);
    if (length2 > 1e-20) hit.normal = n * inversesqrt(length2);
    if (dot(hit.normal, dir) > 0.0) hit.normal = -hit.normal;

    if (ground) {
        vec3 climate = HitVec(points, corner.x * size + HIT_GROUND_CLIMATE) * w.x + HitVec(points, corner.y * size + HIT_GROUND_CLIMATE) * w.y + HitVec(points, corner.z * size + HIT_GROUND_CLIMATE) * w.z;
        float sea = uintBitsToFloat(kind.y);
        if (climate.x < sea) {
            hit.color = mix(vec3(0.04, 0.15, 0.4), vec3(0.10, 0.40, 0.7), clamp(climate.x / max(sea, 1e-5), 0.0, 1.0)); // as terrain.frag
            return hit;
        }
        float nearest = 1e10;
        for (uint i = 0u; i < more.w; i++) {
            float off = distance(climate.yz, uintBitsToFloat(u_Things[more.z + i * 2u + 1u]).xy);
            if (off < nearest) { nearest = off; hit.color = uintBitsToFloat(u_Things[more.z + i * 2u]).rgb; }
        }
        return hit;
    }
    if (more.w > 0u) {
        vec4 row = HitSlot(points, more, corner.x);
        hit.color = row.rgb;
        hit.glow = max(row.a, 0.0);
        hit.glass = row.a < 0.0;
        if (hit.glass) {
            hit.bend = -row.a;
            return hit;
        }
    }
    uint tint = corner.x * size + HIT_VERTEX_COLOR;
    if (points.v[tint + 3u] > 0.001) hit.color *= clamp(HitVec(points, tint), 0.0, 1.0);
    return hit;
}
#define HIT_OF(q, dir) HitOf(uint(rayQueryGetIntersectionInstanceCustomIndexEXT(q, true)), uint(rayQueryGetIntersectionPrimitiveIndexEXT(q, true)), \
    rayQueryGetIntersectionBarycentricsEXT(q, true), rayQueryGetIntersectionWorldToObjectEXT(q, true), dir)
