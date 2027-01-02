// How rays get through glass. Include hit.glsl and define GLASS_SCENE (the scene to trace) and GLASS_PASSES (how many pieces of glass a ray gets
// through) before this. A piece of glass, a pane or a lens, bends a ray once, where the ray meets it. Its far side does nothing more. Once a ray
// has no passes left, glass is as solid to it as a wall.

// Snell's law, once for the whole piece: flat glass with an index of 4 shows things four times as large, and with 1 as they are.
vec3 GlassBend(vec3 dir, vec3 n, float index) {
    vec3 bent = refract(dir, n, 1.0 / index);
    return dot(bent, bent) < 0.5 ? dir : normalize(bent);
}

// Hardware-only opaque shadow query (zero candidate-triangle software loop -> maximum RT-core throughput).
vec3 LightThroughOpaqueMasked(vec3 from, float near, vec3 dir, float far, uint cullMask) {
    rayQueryEXT q;
    rayQueryInitializeEXT(q, GLASS_SCENE, gl_RayFlagsOpaqueEXT | gl_RayFlagsTerminateOnFirstHitEXT, cullMask, from, near, dir, far);
    while (rayQueryProceedEXT(q)) {}
    return rayQueryGetIntersectionTypeEXT(q, true) != gl_RayQueryCommittedIntersectionNoneEXT ? vec3(0.0) : vec3(1.0);
}

// What of a lamp's light arrives, by colour: nothing past something solid. It goes straight on: which way it would have to leave the lamp to
// be bent to here isn't known. Only things with glass on them are looked at closely (SceneRayTracingManager.cs), all others end the ray at once.
vec3 LightThroughMasked(vec3 from, float near, vec3 dir, float far, uint cullMask) {
    if (GLASS_PASSES <= 0) return LightThroughOpaqueMasked(from, near, dir, far, cullMask);
    rayQueryEXT q;
    rayQueryInitializeEXT(q, GLASS_SCENE, gl_RayFlagsTerminateOnFirstHitEXT, cullMask, from, near, dir, far);
    // Triangles come in any order. A pane has a front and a back, a single sheet only one of them.
    vec3 fronts = vec3(1.0), backs = vec3(1.0), color;
    int front = 0, back = 0;
    while (rayQueryProceedEXT(q)) {
        if (rayQueryGetIntersectionTypeEXT(q, false) != gl_RayQueryCandidateIntersectionTriangleEXT) continue;
        if (!HitGlass(uint(rayQueryGetIntersectionInstanceCustomIndexEXT(q, false)), uint(rayQueryGetIntersectionPrimitiveIndexEXT(q, false)), color)) rayQueryConfirmIntersectionEXT(q);
        else {
            if (rayQueryGetIntersectionFrontFaceEXT(q, false)) { front++; fronts *= color; }
            else { back++; backs *= color; }
            if (max(front, back) > GLASS_PASSES) return vec3(0.0);
        }
    }
    if (rayQueryGetIntersectionTypeEXT(q, true) != gl_RayQueryCommittedIntersectionNoneEXT) return vec3(0.0);
    return front >= back ? fronts : backs;
}

vec3 LightThrough(vec3 from, float near, vec3 dir, float far) {
    return LightThroughMasked(from, near, dir, far, 0xFFu);
}

struct GlassRay {
    vec3 from, dir; // where it is and which way it goes; at the end, where it hit
    vec3 kept;      // what the glass on its way let through
    float gone;     // how far it went (m)
    float larger;   // how many times as large things look, about
    int left;       // pieces of glass it still gets through
    bool inside;    // it is in one
    bool front;     // it hit the outside of something
};
GlassRay GlassRayFrom(vec3 from, vec3 dir) { return GlassRay(from, dir, vec3(1.0), 0.0, 1.0, GLASS_PASSES, false, true); }

// Follows a ray through glass to the first thing it doesn't get through. False: there is none.
bool GlassFollow(inout GlassRay ray, float near, float far, out Hit hit) {
    for (int i = 2 * ray.left + 2; i >= 0; i--) {
        rayQueryEXT q;
        rayQueryInitializeEXT(q, GLASS_SCENE, gl_RayFlagsOpaqueEXT, 0xFF, ray.from, near, ray.dir, far);
        while (rayQueryProceedEXT(q)) {}
        if (rayQueryGetIntersectionTypeEXT(q, true) != gl_RayQueryCommittedIntersectionTriangleEXT) return false;
        float t = rayQueryGetIntersectionTEXT(q, true);
        hit = HIT_OF(q, ray.dir);
        ray.front = rayQueryGetIntersectionFrontFaceEXT(q, true);
        ray.from += ray.dir * t;
        ray.gone += t;
        if (!hit.glass) return true;
        // Exiting the far face of a lens/pane (either back-facing OR within 2.5 cm thin-lens exit) must never double-refract!
        if (ray.inside && (!ray.front || t < 0.025)) { ray.inside = false; continue; }
        if (ray.left <= 0) return true;
        ray.left--;
        ray.inside = true;
        ray.kept *= hit.color;
        ray.larger *= hit.ior;
        ray.dir = GlassBend(ray.dir, hit.normal, hit.ior);
    }
    return true;
}
