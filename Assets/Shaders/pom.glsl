// Shared Parallax Occlusion Mapping (POM) & Curved-Surface Silhouette POM (SPOM) library.
// Any material with a height/displacement map packed in the alpha channel of a sampler2DArray (normal.rgb + height.a)
// can include this file for crisp close-range 3D micro-relief and silhouette-carving on sparse spherical meshes.

// Orthonormal cotangent frame for anisotropic trim-sheet UVs:
// Independently unit-normalizes T (+u) and B (+v) with true screen-derivative 1/det handedness (fixing Vulkan Y-down
// inversion AND preventing 4x-8x Y-normal crushing on narrow horizontal trim bands!), and outputs exact physical
// uvPerMeter = (du/dMeter, dv/dMeter) so POM/SPOM marches in true physical world meters in both X and Y!
mat3 pomCotangentFrameAniso(vec3 N, vec3 p, vec2 uv, out vec2 uvPerMeter) {
    vec3 dp1 = dFdx(p);
    vec3 dp2 = dFdy(p);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);

    vec3 dp2perp = cross(dp2, N);
    vec3 dp1perp = cross(N, dp1);
    float det = dot(dp1, dp2perp);
    float invDet = (abs(det) > 1e-12) ? (1.0 / det) : 0.0;
    vec3 gradU = (dp2perp * duv1.x + dp1perp * duv2.x) * invDet;
    vec3 gradV = (dp2perp * duv1.y + dp1perp * duv2.y) * invDet;

    float lenU = length(gradU);
    float lenV = length(gradV);
    uvPerMeter = clamp(vec2(lenU, lenV), vec2(0.01), vec2(2.5));

    vec3 T = lenU > 1e-6 ? (gradU / lenU) : normalize(cross(abs(N.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0), N));
    vec3 B = lenV > 1e-6 ? (gradV / lenV) : normalize(cross(N, T));
    return mat3(T, B, N);
}

// Constructs an orthonormal tangent basis (T, B, N) from screen-space position and UV derivatives (Mikkelsen/Schueler).
mat3 pomCotangentFrame(vec3 N, vec3 p, vec2 uv) {
    vec3 dp1 = dFdx(p);
    vec3 dp2 = dFdy(p);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);

    vec3 dp2perp = cross(dp2, N);
    vec3 dp1perp = cross(N, dp1);
    vec3 T = dp2perp * duv1.x + dp1perp * duv2.x;
    vec3 B = dp2perp * duv1.y + dp1perp * duv2.y;

    float invmax = inversesqrt(max(dot(T, T), dot(B, B)) + 1e-12);
    return mat3(T * invmax, B * invmax, N);
}

// Standard Parallax Occlusion Mapping (linear march + 4 binary refinement steps) for planar/terrain/bark height maps.
// `viewTS` points from surface toward the camera in tangent space (normalized, viewTS.z > 0).
vec2 pomRaymarchArray(
    sampler2DArray normalHeightTex,
    float layer,
    vec2 uv,
    vec2 uvDx,
    vec2 uvDy,
    vec3 viewTS,
    float depthScale,
    int maxSteps,
    out float hitDepth)
{
    hitDepth = 0.0;
    float grazeFade = smoothstep(0.05, 0.28, viewTS.z);
    depthScale *= grazeFade;
    if (depthScale <= 1e-4) return uv;

    float nz = max(viewTS.z, 0.25);
    int steps = int(mix(float(maxSteps), max(4.0, float(maxSteps) * 0.45), clamp(viewTS.z, 0.0, 1.0)));
    float layerStep = 1.0 / float(steps);
    vec2 deltaUV = (viewTS.xy / nz) * (depthScale * layerStep);

    vec2 prevUV = uv;
    float prevLayer = 0.0;
    vec2 curUV = uv;
    float curLayer = 0.0;
    float h = textureGrad(normalHeightTex, vec3(curUV, layer), uvDx, uvDy).a;

    // Linear search until ray drops below heightfield (1.0 - h is depth from top crest)
    for (int i = 0; i < maxSteps; i++) {
        if (i >= steps || curLayer >= (1.0 - h)) break;
        prevUV = curUV;
        prevLayer = curLayer;
        curUV -= deltaUV;
        curLayer += layerStep;
        h = textureGrad(normalHeightTex, vec3(curUV, layer), uvDx, uvDy).a;
    }

    // Strictly bracketed 4-step binary refinement between [prev, cur] (never steps into negative depth!)
    if (curLayer > prevLayer) {
        vec2 loUV = prevUV, hiUV = curUV;
        float loD = prevLayer, hiD = curLayer;
        for (int b = 0; b < 4; b++) {
            vec2 midUV = 0.5 * (loUV + hiUV);
            float midD = 0.5 * (loD + hiD);
            float midSurf = 1.0 - textureGrad(normalHeightTex, vec3(midUV, layer), uvDx, uvDy).a;
            if (midD >= midSurf) { hiUV = midUV; hiD = midD; }
            else                 { loUV = midUV; loD = midD; }
        }
        curUV = hiUV;
        curLayer = hiD;
    }

    hitDepth = clamp(curLayer, 0.0, 1.0);
    return curUV;
}

// Curved-Surface Silhouette Parallax Occlusion Mapping (SPOM) for sparse convex/spherical meshes (e.g. boulders):
// Bends the ray relative to the local convex curvature so grazing silhouettes genuinely carve jagged rock outlines.
// Returns true if the ray hits displaced rock; returns false if the ray exits the convex shell (caller should `discard`).
bool spomCurvedArray(
    sampler2DArray normalHeightTex,
    float layer,
    vec2 uv,
    vec2 uvDx,
    vec2 uvDy,
    vec3 viewTS,
    float depthScale,
    float curvature,
    int maxSteps,
    out vec2 outUV,
    out float hitDepth)
{
    outUV = uv;
    hitDepth = 0.0;
    if (depthScale <= 1e-4) return true;

    float vz = clamp(viewTS.z, 0.04, 1.0);
    // At grazing angles (small vz), take more steps and allow the curved silhouette ray to miss the rock shell.
    int steps = int(mix(float(maxSteps), max(6.0, float(maxSteps) * 0.5), vz));
    float dt = 1.0 / float(steps);

    // Clamp lateral step softly so extreme grazing rays march cleanly across the rock without stretching infinitely
    vec2 rayDir = viewTS.xy / max(vz, 0.24);
    // Convex silhouette curvature term: rises quadratically along the ray when grazing a convex hull!
    float graze = 1.0 - vz;
    float curveDrop = curvature * graze * graze * 1.65;

    float prevDepth = 0.0;
    vec2 prevUV = uv;
    float curDepth = 0.0;
    vec2 curUV = uv;
    bool hit = false;

    for (int i = 0; i < maxSteps; i++) {
        if (i >= steps) break;
        float t = float(i + 1) * dt;
        // Ray bends deeper into the heightfield as the convex sphere curves away underneath it
        float rayDepth = t + curveDrop * (t * t);
        if (rayDepth > 1.08) {
            break; // Exited the convex displacement shell without hitting rock -> carve silhouette!
        }

        vec2 testUV = uv - rayDir * (depthScale * t);
        float surfDepth = 1.0 - textureGrad(normalHeightTex, vec3(testUV, layer), uvDx, uvDy).a;

        if (rayDepth >= surfDepth) {
            // Binary refine between [prev, current]
            vec2 loUV = prevUV, hiUV = testUV;
            float loD = prevDepth, hiD = rayDepth;
            for (int b = 0; b < 4; b++) {
                vec2 midUV = 0.5 * (loUV + hiUV);
                float midD = 0.5 * (loD + hiD);
                float midSurf = 1.0 - textureGrad(normalHeightTex, vec3(midUV, layer), uvDx, uvDy).a;
                if (midD >= midSurf) { hiUV = midUV; hiD = midD; }
                else { loUV = midUV; loD = midD; }
            }
            outUV = hiUV;
            hitDepth = clamp(hiD, 0.0, 1.0);
            hit = true;
            break;
        }
        prevUV = testUV;
        prevDepth = rayDepth;
        curUV = testUV;
        curDepth = rayDepth;
    }

    // Only discard at genuinely convex grazing silhouettes (so front-facing rock interiors never get holes)
    if (!hit) {
        if (graze > 0.32 && curvature > 0.05) return false;
        outUV = curUV;
        hitDepth = clamp(curDepth, 0.0, 1.0);
    }
    return true;
}

// Parallax Occlusion Mapping reading micro-height from channel B of a detail sampler2DArray (e.g. u_SurfaceDetail:
// human skin pores, leather pebble grain, wood grain, brushed metal).
vec2 pomRaymarchDetailB(
    sampler2DArray detailTex,
    float layer,
    vec2 uv,
    vec2 uvDx,
    vec2 uvDy,
    vec3 viewTS,
    float depthScale,
    int maxSteps,
    out float hitDepth)
{
    hitDepth = 0.0;
    depthScale *= smoothstep(0.06, 0.30, viewTS.z);
    if (depthScale <= 1e-5) return uv;

    float nz = max(viewTS.z, 0.28);
    int steps = int(mix(float(maxSteps), max(4.0, float(maxSteps) * 0.5), clamp(viewTS.z, 0.0, 1.0)));
    float layerStep = 1.0 / float(steps);
    vec2 deltaUV = (viewTS.xy / nz) * (depthScale * layerStep);

    vec2 prevUV = uv, curUV = uv;
    float prevLayer = 0.0, curLayer = 0.0;
    float h = textureGrad(detailTex, vec3(curUV, layer), uvDx, uvDy).b;

    for (int i = 0; i < maxSteps; i++) {
        if (i >= steps || curLayer >= (1.0 - h)) break;
        prevUV = curUV; prevLayer = curLayer;
        curUV -= deltaUV;
        curLayer += layerStep;
        h = textureGrad(detailTex, vec3(curUV, layer), uvDx, uvDy).b;
    }

    if (curLayer > prevLayer) {
        vec2 loUV = prevUV, hiUV = curUV;
        float loD = prevLayer, hiD = curLayer;
        for (int b = 0; b < 3; b++) {
            vec2 midUV = 0.5 * (loUV + hiUV);
            float midD = 0.5 * (loD + hiD);
            float midSurf = 1.0 - textureGrad(detailTex, vec3(midUV, layer), uvDx, uvDy).b;
            if (midD >= midSurf) { hiUV = midUV; hiD = midD; }
            else                 { loUV = midUV; loD = midD; }
        }
        curUV = hiUV; curLayer = hiD;
    }

    hitDepth = clamp(curLayer, 0.0, 1.0);
    return curUV;
}

// Parallax Occlusion Mapping for recessed body wounds/cuts stored in u_BodyDamage.r (0 = intact skin, 1 = deep wound).
vec2 pomRaymarchWoundR(
    sampler2DArray damageTex,
    float layer,
    vec2 uv,
    vec2 uvDx,
    vec2 uvDy,
    vec3 viewTS,
    float depthScale,
    int maxSteps,
    out float hitDepth)
{
    hitDepth = 0.0;
    depthScale *= smoothstep(0.06, 0.30, viewTS.z);
    if (depthScale <= 1e-5) return uv;

    // Quick reject on undamaged skin (zero extra taps across 99% of body pixels!)
    float d0 = textureGrad(damageTex, vec3(uv, layer), uvDx, uvDy).r;
    if (d0 < 0.02) return uv;

    float nz = max(viewTS.z, 0.25);
    int steps = int(mix(float(maxSteps), max(4.0, float(maxSteps) * 0.5), clamp(viewTS.z, 0.0, 1.0)));
    float layerStep = 1.0 / float(steps);
    vec2 deltaUV = (viewTS.xy / nz) * (depthScale * layerStep);

    vec2 prevUV = uv, curUV = uv;
    float prevLayer = 0.0, curLayer = 0.0;
    float woundDepth = d0; // depth below intact skin surface (0 = top, 1 = deepest cavity)

    for (int i = 0; i < maxSteps; i++) {
        if (i >= steps || curLayer >= woundDepth) break;
        prevUV = curUV; prevLayer = curLayer;
        curUV -= deltaUV;
        curLayer += layerStep;
        woundDepth = textureGrad(damageTex, vec3(curUV, layer), uvDx, uvDy).r;
    }

    if (curLayer > prevLayer) {
        vec2 loUV = prevUV, hiUV = curUV;
        float loD = prevLayer, hiD = curLayer;
        for (int b = 0; b < 3; b++) {
            vec2 midUV = 0.5 * (loUV + hiUV);
            float midD = 0.5 * (loD + hiD);
            float midWound = textureGrad(damageTex, vec3(midUV, layer), uvDx, uvDy).r;
            if (midD >= midWound) { hiUV = midUV; hiD = midD; }
            else                  { loUV = midUV; loD = midD; }
        }
        curUV = hiUV; curLayer = hiD;
    }

    hitDepth = clamp(curLayer, 0.0, 1.0);
    return curUV;
}

// Parallax Occlusion Mapping for standard 2D normal+height maps (height packed in normal.a).
// Clamps V displacement softly when near horizontal trim-sheet strip boundaries so adjacent bands never bleed.
vec2 pomRaymarch2D(
    sampler2D normalHeightTex,
    vec2 uv,
    vec2 uvDx,
    vec2 uvDy,
    vec3 viewTS,
    float depthScale,
    int maxSteps,
    out float hitDepth)
{
    hitDepth = 0.0;
    depthScale *= smoothstep(0.06, 0.28, viewTS.z);
    if (depthScale <= 1e-5) return uv;

    float h0 = textureGrad(normalHeightTex, uv, uvDx, uvDy).a;
    // Fast bypass for opaque 1.0 alpha normal maps that do not carry height data
    if (h0 > 0.996) return uv;

    float nz = max(viewTS.z, 0.26);
    int steps = int(mix(float(maxSteps), max(4.0, float(maxSteps) * 0.5), clamp(viewTS.z, 0.0, 1.0)));
    float layerStep = 1.0 / float(steps);
    // Keep lateral V step slightly damped to stay clean inside horizontal V-strips of trim sheets
    vec2 rayStep = (viewTS.xy / nz) * (depthScale * layerStep);
    rayStep.y *= 0.55;

    vec2 prevUV = uv, curUV = uv;
    float prevLayer = 0.0, curLayer = 0.0;
    float h = h0;

    for (int i = 0; i < maxSteps; i++) {
        if (i >= steps || curLayer >= (1.0 - h)) break;
        prevUV = curUV; prevLayer = curLayer;
        curUV -= rayStep;
        curLayer += layerStep;
        h = textureGrad(normalHeightTex, curUV, uvDx, uvDy).a;
    }

    if (curLayer > prevLayer) {
        vec2 loUV = prevUV, hiUV = curUV;
        float loD = prevLayer, hiD = curLayer;
        for (int b = 0; b < 4; b++) {
            vec2 midUV = 0.5 * (loUV + hiUV);
            float midD = 0.5 * (loD + hiD);
            float midSurf = 1.0 - textureGrad(normalHeightTex, midUV, uvDx, uvDy).a;
            if (midD >= midSurf) { hiUV = midUV; hiD = midD; }
            else                 { loUV = midUV; loD = midD; }
        }
        curUV = hiUV; curLayer = hiD;
    }

    hitDepth = clamp(curLayer, 0.0, 1.0);
    return curUV;
}

// Curved-Surface Silhouette POM (SPOM) for 2D normal+height maps (height packed in normal.a).
// On curved meshes (turrets, arches, columns, rounded stone) bends the ray by local curvature so
// grazing silhouettes genuinely carve micro-relief profiles; on flat faces behaves as enhanced POM.
bool spomCurved2D(
    sampler2D normalHeightTex,
    vec2 uv,
    vec2 uvDx,
    vec2 uvDy,
    vec3 viewTS,
    float depthScale,
    float curvature,
    int maxSteps,
    out vec2 outUV,
    out float hitDepth)
{
    outUV = uv;
    hitDepth = 0.0;
    if (depthScale <= 1e-5) return true;

    float h0 = textureGrad(normalHeightTex, uv, uvDx, uvDy).a;
    if (h0 > 0.996) return true;

    float vz = clamp(viewTS.z, 0.05, 1.0);
    int steps = int(mix(float(maxSteps), max(5.0, float(maxSteps) * 0.5), vz));
    float dt = 1.0 / float(steps);

    vec2 rayDir = viewTS.xy / max(vz, 0.25);
    rayDir.y *= 0.55; // trim-sheet V-strip safety
    float graze = 1.0 - vz;
    float curveDrop = curvature * graze * graze * 1.45;

    float prevDepth = 0.0;
    vec2 prevUV = uv;
    float curDepth = 0.0;
    vec2 curUV = uv;
    bool hit = false;

    for (int i = 0; i < maxSteps; i++) {
        if (i >= steps) break;
        float t = float(i + 1) * dt;
        float rayDepth = t + curveDrop * (t * t);
        if (rayDepth > 1.08) break;

        vec2 testUV = uv - rayDir * (depthScale * t);
        float surfDepth = 1.0 - textureGrad(normalHeightTex, testUV, uvDx, uvDy).a;

        if (rayDepth >= surfDepth) {
            vec2 loUV = prevUV, hiUV = testUV;
            float loD = prevDepth, hiD = rayDepth;
            for (int b = 0; b < 4; b++) {
                vec2 midUV = 0.5 * (loUV + hiUV);
                float midD = 0.5 * (loD + hiD);
                float midSurf = 1.0 - textureGrad(normalHeightTex, midUV, uvDx, uvDy).a;
                if (midD >= midSurf) { hiUV = midUV; hiD = midD; }
                else                 { loUV = midUV; loD = midD; }
            }
            outUV = hiUV;
            hitDepth = clamp(hiD, 0.0, 1.0);
            hit = true;
            break;
        }
        prevUV = testUV;
        prevDepth = rayDepth;
        curUV = testUV;
        curDepth = rayDepth;
    }

    if (!hit) {
        if (graze > 0.36 && curvature > 0.12) return false;
        outUV = curUV;
        hitDepth = clamp(curDepth, 0.0, 1.0);
    }
    return true;
}

// Physical-meter anisotropic Parallax Occlusion Mapping for horizontal trim sheets (24 steps + 5 binary refinements):
// `uvDepth = heightMeters * uvPerMeter` ensures identical physical 3D relief depth along both U and V regardless of
// trim-band height, while `vBounds` clamps V cleanly inside the active horizontal strip so adjacent bands never bleed!
vec2 pomRaymarchTrim2D(
    sampler2D normalHeightTex,
    vec2 uv,
    vec2 uvDx,
    vec2 uvDy,
    vec3 viewTS,
    vec2 uvDepth,
    vec2 vBounds,
    int maxSteps,
    out float hitDepth)
{
    hitDepth = 0.0;
    float grazeFade = smoothstep(0.04, 0.22, viewTS.z);
    uvDepth *= grazeFade;
    if (max(uvDepth.x, uvDepth.y) <= 1e-5) return uv;

    float h0 = textureGrad(normalHeightTex, uv, uvDx, uvDy).a;
    if (h0 > 0.996) return uv;

    float nz = max(viewTS.z, 0.20);
    int steps = clamp(int(mix(float(maxSteps), max(3.0, float(maxSteps) * 0.55), clamp(viewTS.z, 0.0, 1.0))), 3, maxSteps);
    float layerStep = 1.0 / float(steps);
    vec2 rayStep = (viewTS.xy / nz) * uvDepth * layerStep;

    vec2 prevUV = uv, curUV = uv;
    float prevLayer = 0.0, curLayer = 0.0;
    float h = h0;

    for (int i = 0; i < maxSteps; i++) {
        if (i >= steps || curLayer >= (1.0 - h)) break;
        prevUV = curUV; prevLayer = curLayer;
        curUV -= rayStep;
        curUV.y = clamp(curUV.y, vBounds.x, vBounds.y);
        curLayer += layerStep;
        h = textureGrad(normalHeightTex, curUV, uvDx, uvDy).a;
    }

    if (curLayer > prevLayer) {
        int binSteps = maxSteps >= 10 ? 4 : (maxSteps >= 6 ? 3 : 2);
        vec2 loUV = prevUV, hiUV = curUV;
        float loD = prevLayer, hiD = curLayer;
        for (int b = 0; b < 4; b++) {
            if (b >= binSteps) break;
            vec2 midUV = 0.5 * (loUV + hiUV);
            midUV.y = clamp(midUV.y, vBounds.x, vBounds.y);
            float midD = 0.5 * (loD + hiD);
            float midSurf = 1.0 - textureGrad(normalHeightTex, midUV, uvDx, uvDy).a;
            if (midD >= midSurf) { hiUV = midUV; hiD = midD; }
            else                 { loUV = midUV; loD = midD; }
        }
        curUV = hiUV; curLayer = hiD;
    }

    hitDepth = clamp(curLayer, 0.0, 1.0);
    return curUV;
}

// Physical-meter anisotropic Curved-Surface Silhouette POM (SPOM) for curved trim-sheeted architecture (turrets, arches, columns).
bool spomCurvedTrim2D(
    sampler2D normalHeightTex,
    vec2 uv,
    vec2 uvDx,
    vec2 uvDy,
    vec3 viewTS,
    vec2 uvDepth,
    vec2 vBounds,
    float curvature,
    int maxSteps,
    out vec2 outUV,
    out float hitDepth)
{
    outUV = uv;
    hitDepth = 0.0;
    if (max(uvDepth.x, uvDepth.y) <= 1e-5) return true;

    float h0 = textureGrad(normalHeightTex, uv, uvDx, uvDy).a;
    if (h0 > 0.996) return true;

    float vz = clamp(viewTS.z, 0.05, 1.0);
    int steps = clamp(int(mix(float(maxSteps), max(3.0, float(maxSteps) * 0.55), vz)), 3, maxSteps);
    float dt = 1.0 / float(steps);

    vec2 rayDir = (viewTS.xy / max(vz, 0.22)) * uvDepth;
    float graze = 1.0 - vz;
    float curveDrop = curvature * graze * graze * 1.55;

    float prevDepth = 0.0;
    vec2 prevUV = uv;
    float curDepth = 0.0;
    vec2 curUV = uv;
    bool hit = false;

    for (int i = 0; i < maxSteps; i++) {
        if (i >= steps) break;
        float t = float(i + 1) * dt;
        float rayDepth = t + curveDrop * (t * t);
        if (rayDepth > 1.08) break;

        vec2 testUV = uv - rayDir * t;
        testUV.y = clamp(testUV.y, vBounds.x, vBounds.y);
        float surfDepth = 1.0 - textureGrad(normalHeightTex, testUV, uvDx, uvDy).a;

        if (rayDepth >= surfDepth) {
            int binSteps = maxSteps >= 10 ? 4 : (maxSteps >= 6 ? 3 : 2);
            vec2 loUV = prevUV, hiUV = testUV;
            float loD = prevDepth, hiD = rayDepth;
            for (int b = 0; b < 4; b++) {
                if (b >= binSteps) break;
                vec2 midUV = 0.5 * (loUV + hiUV);
                midUV.y = clamp(midUV.y, vBounds.x, vBounds.y);
                float midD = 0.5 * (loD + hiD);
                float midSurf = 1.0 - textureGrad(normalHeightTex, midUV, uvDx, uvDy).a;
                if (midD >= midSurf) { hiUV = midUV; hiD = midD; }
                else                 { loUV = midUV; loD = midD; }
            }
            outUV = hiUV;
            hitDepth = clamp(hiD, 0.0, 1.0);
            hit = true;
            break;
        }
        prevUV = testUV; prevDepth = rayDepth;
        curUV = testUV; curDepth = rayDepth;
    }

    if (!hit) {
        if (graze > 0.34 && curvature > 0.12) return false;
        outUV = curUV;
        hitDepth = clamp(curDepth, 0.0, 1.0);
    }
    return true;
}
