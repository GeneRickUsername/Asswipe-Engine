// What a ray has hit (SceneHitTable.cs): its colour, which way it faces and how much it glows. Declare HIT_THINGS (a set 0 binding)
// before this and require GL_EXT_buffer_reference and GL_EXT_buffer_reference_uvec2.
layout(buffer_reference, std430, buffer_reference_align = 4) readonly buffer HitFloats { float v[]; };
layout(buffer_reference, std430, buffer_reference_align = 4) readonly buffer HitUints { uint v[]; };
layout(std430, set = 0, binding = HIT_THINGS) readonly buffer HitThings { uvec4 u_Things[]; };

// Floats of a vertex: Vertex.cs and GroundVertex.cs.
const uint HIT_VERTEX = 24u, HIT_VERTEX_NORMAL = 3u, HIT_VERTEX_COLOR = 8u, HIT_VERTEX_SLOT = 20u;
const uint HIT_GROUND = 9u, HIT_GROUND_CLIMATE = 6u;

struct Hit { vec3 color; float glow; vec3 normal; bool glass; float ior; bool water; float roughness; float specular; uint materialId; float translucency; float viewRoughness; };

float HitHash(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float HitNoise(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = HitHash(i), b = HitHash(i + vec2(1.0, 0.0));
    float c = HitHash(i + vec2(0.0, 1.0)), d = HitHash(i + vec2(1.0, 1.0));
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

vec3 HitVec(HitFloats from, uint at) { return vec3(from.v[at], from.v[at + 1u], from.v[at + 2u]); }

// The pair of rows for a triangle's material slot (SceneHitTable.cs):
//   [2*s + 0]: rgb colour, w glow (or -ior for glass)
//   [2*s + 1]: (roughness, specular, materialId + viewRoughness, translucency)
uint HitSlotIndex(HitFloats points, uvec4 rows, uint corner) {
    float along = clamp(points.v[corner * HIT_VERTEX + HIT_VERTEX_SLOT], 0.0, 1.0); // as gbuffer.vert
    return rows.z + min(uint(along * float(rows.w)), rows.w - 1u) * 2u;
}
vec4 HitSlot(HitFloats points, uvec4 rows, uint corner) {
    return uintBitsToFloat(u_Things[HitSlotIndex(points, rows, corner)]);
}
vec4 HitSlotSurface(HitFloats points, uvec4 rows, uint corner) {
    return uintBitsToFloat(u_Things[HitSlotIndex(points, rows, corner) + 1u]);
}

// Whether a triangle is glass, and its colour.
bool HitGlass(uint thing, uint triangle, out vec3 color) {
    color = vec3(1.0);
    uvec4 at = u_Things[thing * 4u], rows = u_Things[thing * 4u + 1u], kind = u_Things[thing * 4u + 3u];
    if (rows.w == 0u || kind.x == 1u) return false;
    vec4 row = HitSlot(HitFloats(at.xy), rows, HitUints(at.zw).v[triangle * 3u]);
    color = row.rgb;
    return row.a < 0.0;
}

// `toObject` is the ray query's world to object matrix. The normal comes back toward where the ray came from.
Hit HitOf(uint thing, uint triangle, vec2 bary, mat4x3 toObject, vec3 dir, vec3 worldPos) {
    uvec4 at = u_Things[thing * 4u], more = u_Things[thing * 4u + 1u];
    vec4 look = uintBitsToFloat(u_Things[thing * 4u + 2u]);
    uvec4 kind = u_Things[thing * 4u + 3u];
    Hit hit = Hit(look.rgb, look.a, -dir, false, 1.0, false, 0.72, 0.35, 0u, 0.0, 0.0);
    if (at.x == 0u && at.y == 0u) return hit;
    HitFloats points = HitFloats(at.xy);
    HitUints triangles = HitUints(at.zw);
    uvec3 corner = uvec3(triangles.v[triangle * 3u], triangles.v[triangle * 3u + 1u], triangles.v[triangle * 3u + 2u]);
    vec3 w = vec3(1.0 - bary.x - bary.y, bary);
    bool ground = kind.x == 1u;
    uint size = ground ? HIT_GROUND : HIT_VERTEX;
    vec3 n;
    if (more.x != 0u || more.y != 0u) { // a body in a pose (interleaved pos3 + smooth normal3, stride 6 floats)
        HitFloats posed = HitFloats(more.xy);
        n = HitVec(posed, corner.x * 6u + 3u) * w.x
          + HitVec(posed, corner.y * 6u + 3u) * w.y
          + HitVec(posed, corner.z * 6u + 3u) * w.z;
    } else n = HitVec(points, corner.x * size + HIT_VERTEX_NORMAL) * w.x + HitVec(points, corner.y * size + HIT_VERTEX_NORMAL) * w.y + HitVec(points, corner.z * size + HIT_VERTEX_NORMAL) * w.z;
    n = n * mat3(toObject);
    float length2 = dot(n, n);
    if (length2 > 1e-20) hit.normal = n * inversesqrt(length2);
    if (dot(hit.normal, dir) > 0.0) hit.normal = -hit.normal;

    if (ground) {
        vec3 climate = HitVec(points, corner.x * size + HIT_GROUND_CLIMATE) * w.x + HitVec(points, corner.y * size + HIT_GROUND_CLIMATE) * w.y + HitVec(points, corner.z * size + HIT_GROUND_CLIMATE) * w.z;
        float sea = uintBitsToFloat(kind.y);
        if (climate.x < sea) {
            // Underwater seabed hit: return ocean depth color & mark as water (materialId = 14u matching SurfaceLighting.yml)
            float shallow = clamp(climate.x / max(sea, 1e-5), 0.0, 1.0);
            hit.color = mix(vec3(0.010, 0.055, 0.16), vec3(0.030, 0.17, 0.34), shallow * shallow);
            hit.water = true;
            hit.roughness = 0.08;
            hit.specular = 0.95;
            hit.materialId = 14u;
            hit.translucency = 0.0;
            hit.viewRoughness = 0.1;
            return hit;
        }
        float nearest = 1e10, second = 1e10;
        vec3 colA = hit.color, colB = hit.color;
        for (uint i = 0u; i < more.w; i++) {
            float off = distance(climate.yz, uintBitsToFloat(u_Things[more.z + i * 2u + 1u]).xy);
            if (off < nearest) {
                second = nearest; colB = colA;
                nearest = off; colA = uintBitsToFloat(u_Things[more.z + i * 2u]).rgb;
            } else if (off < second) {
                second = off; colB = uintBitsToFloat(u_Things[more.z + i * 2u]).rgb;
            }
        }
        float border = clamp(0.5 - (second - nearest) / 0.04, 0.0, 0.5);
        hit.color = (more.w > 1u && border > 0.0) ? mix(colA, colB, border) : colA;
#ifndef HIT_FAST_GROUND
        // Triplanar multi-scale terrain grain (works identically at poles AND planet equators - never assumes +Y is up!)
        vec3 triW = pow(abs(hit.normal), vec3(4.0));
        triW /= max(triW.x + triW.y + triW.z, 1e-5);
        float nMacro = HitNoise(worldPos.zy * 0.16) * triW.x + HitNoise(worldPos.xz * 0.16) * triW.y + HitNoise(worldPos.xy * 0.16) * triW.z;
        float nMid   = HitNoise(worldPos.zy * 1.15 + vec2(11.7, 4.3)) * triW.x
                     + HitNoise(worldPos.xz * 1.15 + vec2(11.7, 4.3)) * triW.y
                     + HitNoise(worldPos.xy * 1.15 + vec2(11.7, 4.3)) * triW.z;
        float nFine  = HitNoise(worldPos.zy * 4.8  + vec2(3.1, 19.7)) * triW.x
                     + HitNoise(worldPos.xz * 4.8  + vec2(3.1, 19.7)) * triW.y
                     + HitNoise(worldPos.xy * 4.8  + vec2(3.1, 19.7)) * triW.z;
        float grain  = 0.78 + 0.24 * nMacro + 0.16 * (nMid - 0.5) + 0.08 * (nFine - 0.5);
        // Subtle earthy patch variation matching terrain.frag's biome mottling without overriding equator biomes with grey rock!
        float patchMask = smoothstep(0.60, 0.80, nMacro * 0.7 + nMid * 0.3);
        vec3 warmEarth = mix(hit.color * vec3(1.06, 0.94, 0.76), vec3(0.58, 0.49, 0.34), 0.32);
        hit.color = mix(hit.color, warmEarth, patchMask * 0.45) * grain;
        // Tangent-space normal micro-relief (latitude-independent) for crisp sun-shaded sand & grass detail
        vec3 refAxis = abs(hit.normal.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
        vec3 t1 = normalize(cross(hit.normal, refAxis));
        vec3 t2 = cross(hit.normal, t1);
        vec3 reliefN = normalize(hit.normal + t1 * ((nMid - 0.5) * 0.18) + t2 * ((nFine - 0.5) * 0.16));
        hit.normal = dot(reliefN, dir) > 0.0 ? -reliefN : reliefN;
#endif
        hit.roughness = 0.86;
        hit.specular = 0.24;
        hit.materialId = 4u; // stone/wood matte dielectric LUT row
        hit.translucency = 0.0;
        hit.viewRoughness = 0.15;
        return hit;
    }
    if (more.w > 0u) {
        vec4 row = HitSlot(points, more, corner.x);
        hit.color = row.rgb;
        hit.glow = max(row.a, 0.0);
        hit.glass = row.a < 0.0;
        if (hit.glass) {
            hit.ior = -row.a;
            return hit;
        }
        vec4 surf = HitSlotSurface(points, more, corner.x);
        hit.roughness = clamp(surf.x, 0.04, 1.0);
        hit.specular = clamp(surf.y, 0.0, 1.0);
        hit.materialId = min(uint(surf.z), 15u);
        hit.viewRoughness = fract(surf.z);
        hit.translucency = clamp(surf.w, 0.0, 1.0);
    }
    uint tint = corner.x * size + HIT_VERTEX_COLOR;
    if (points.v[tint + 3u] > 0.001) hit.color *= clamp(HitVec(points, tint), 0.0, 1.0);
    return hit;
}
#define HIT_OF(q, dir) HitOf(uint(rayQueryGetIntersectionInstanceCustomIndexEXT(q, true)), uint(rayQueryGetIntersectionPrimitiveIndexEXT(q, true)), \
    rayQueryGetIntersectionBarycentricsEXT(q, true), rayQueryGetIntersectionWorldToObjectEXT(q, true), dir, \
    rayQueryGetWorldRayOriginEXT(q) + rayQueryGetWorldRayDirectionEXT(q) * rayQueryGetIntersectionTEXT(q, true))
