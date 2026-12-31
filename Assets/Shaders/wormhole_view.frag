#version 460
#extension GL_EXT_ray_query : require
#extension GL_EXT_buffer_reference : require
#extension GL_EXT_buffer_reference_uvec2 : require
#extension GL_GOOGLE_include_directive : require
#include "wormhole.glsl"

// True 4D Curved-Space Morris-Thorne / Ellis TLAS Ray-Traced Wormhole (WormholePass.cs).
// Zero cubemaps: integrates exact 4D spatial geodesics ds^2 = dl^2 + r(l)^2 dOmega^2 via RK4
// directly against the live Vulkan hardware TLAS (u_Scene) across Near space, the curved 4D
// throat's local-origin space, and Far space, then shades hits with PBR + ray-traced shadows + GI.

layout(set = 0, binding = 6) uniform sampler2D u_SceneDepth;
layout(set = 0, binding = 8) uniform sampler2D u_Before;
layout(set = 1, binding = 0) uniform accelerationStructureEXT u_Scene;

#define PROBE_LIGHT 10
#define PROBE_TABLE 11
#define PROBE_PLACES 12
#define PROBE_TRUST 13
#include "probes.glsl"

const float PI = 3.14159265359;
const float FOREVER = 1e9;
const float WORMHOLE_FAR = 15000.0;
const int FAR_SIDE = 0, NEAR_SIDE = 1;

#define HIT_THINGS 9
#include "hit.glsl"

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color;

// =========================================================================
// 4D Morris-Thorne / Ellis Embedding: r(l) = a + sqrt(M^2 + x^2) - M
// =========================================================================
float RadiusAt(float l, float a, float h, float M) {
    float x = max(0.0, abs(l) - h);
    return a + sqrt(M * M + x * x) - M;
}

float RadiusDeriv(float l, float h, float M) {
    float al = abs(l);
    if (al <= h) return 0.0;
    float x = al - h;
    float d = x * inversesqrt(M * M + x * x);
    return l >= 0.0 ? d : -d;
}

float ProperFromRadius(float r, float a, float h, float M) {
    float d = max(0.0, r - a);
    float term = d + M;
    return h + sqrt(max(0.0, term * term - M * M));
}

// 4th-order Runge-Kutta step on: dl/ds = vl, dvl/ds = B^2 * r'(l) / r(l)^3, dphi/ds = B / r(l)^2
void StepRK4(inout float l, inout float vl, inout float phi, float B, float ds, float a, float h, float M) {
    float b2 = B * B;

    float r1 = RadiusAt(l, a, h, M);
    float invR1 = 1.0 / (r1 * r1);
    float k1l = vl;
    float k1v = b2 * RadiusDeriv(l, h, M) * invR1 / r1;
    float k1p = B * invR1;

    float l2 = l + 0.5 * ds * k1l, v2 = vl + 0.5 * ds * k1v;
    float r2 = RadiusAt(l2, a, h, M);
    float invR2 = 1.0 / (r2 * r2);
    float k2l = v2;
    float k2v = b2 * RadiusDeriv(l2, h, M) * invR2 / r2;
    float k2p = B * invR2;

    float l3 = l + 0.5 * ds * k2l, v3 = vl + 0.5 * ds * k2v;
    float r3 = RadiusAt(l3, a, h, M);
    float invR3 = 1.0 / (r3 * r3);
    float k3l = v3;
    float k3v = b2 * RadiusDeriv(l3, h, M) * invR3 / r3;
    float k3p = B * invR3;

    float l4 = l + ds * k3l, v4 = vl + ds * k3v;
    float r4 = RadiusAt(l4, a, h, M);
    float invR4 = 1.0 / (r4 * r4);
    float k4l = v4;
    float k4v = b2 * RadiusDeriv(l4, h, M) * invR4 / r4;
    float k4p = B * invR4;

    l += (ds / 6.0) * (k1l + 2.0 * k2l + 2.0 * k3l + k4l);
    vl += (ds / 6.0) * (k1v + 2.0 * k2v + 2.0 * k3v + k4v);
    phi += (ds / 6.0) * (k1p + 2.0 * k2p + 2.0 * k3p + k4p);
}

// Map 4D geodesic point -> 3D world space in Near, Throat, or Far space.
vec3 PointInNear(vec3 nearCenter, vec4 nearFacing, float r, vec3 nLocal) {
    return nearCenter + Turn(nearFacing, nLocal * r);
}

vec3 PointInFar(vec3 farCenter, vec4 farFacing, float r, vec3 nLocal) {
    vec3 mirrored = vec3(nLocal.x, nLocal.y, -nLocal.z);
    return farCenter + Turn(farFacing, mirrored * r);
}

vec3 PointInThroat(vec3 throatCenter, float sunk, float flipSign, float a, float l, vec3 nLocal) {
    float around = atan(nLocal.x, nLocal.z) - PI * 0.5;
    if (around < -PI) around += 2.0 * PI;
    float side = around * a;
    float up = (asin(clamp(nLocal.y, -1.0, 1.0)) + sunk) * a;
    return throatCenter + vec3(side * flipSign, up, l * flipSign);
}

// =========================================================================
// Screen projection & depth helpers (for foreground occlusion + outer blend)
// =========================================================================
float SceneDepth(ivec2 pixel) {
    float depth = texelFetch(u_SceneDepth, pixel, 0).r;
    float near = holes[pc.at.x].forward.w, far = holes[pc.at.x].right.w;
    return depth > 0.0 ? near * far / (depth * (far - near) + near) : FOREVER;
}

vec2 InPicture(vec3 dirFromCamera) {
    vec3 right = holes[pc.at.x].right.xyz, up = holes[pc.at.x].up.xyz;
    float deep = dot(dirFromCamera, holes[pc.at.x].forward.xyz);
    return deep > 1e-4 * length(dirFromCamera)
        ? vec2(dot(dirFromCamera, right) / dot(right, right), -dot(dirFromCamera, up) / dot(up, up)) / deep
        : vec2(9.0);
}

// =========================================================================
// PBR + Ray-Traced Shadow + GI Shading on TLAS Hit
// =========================================================================
float RangeFalloff(float dist, float range) {
    float x = dist / max(range, 1e-4);
    float window = clamp(1.0 - x * x * x * x, 0.0, 1.0);
    return window * window / (1.0 + 0.09 * dist + 0.032 * dist * dist);
}

vec3 SkyColor(int sideIdx, vec3 worldDir, bool inThroat, bool inside) {
    float exposure = holes[pc.at.x].up.w;
    // Photons trapped orbiting eternally inside an empty throat fade to dark horizon (never flat grey wall leak!).
    if (inThroat) return vec3(0.0);
    // On the near side (when outside the throat), reuse the real atmospheric sky from u_Before so there is zero seam!
    if (sideIdx == NEAR_SIDE && !inside) {
        vec2 at = InPicture(worldDir);
        ivec2 sz = textureSize(u_SceneDepth, 0);
        if (max(abs(at.x), abs(at.y)) < 0.995) {
            vec2 uv = at * 0.5 + 0.5;
            ivec2 px = ivec2(uv * vec2(sz));
            if (texelFetch(u_SceneDepth, px, 0).r <= 0.0)
                return textureLod(u_Before, uv, 0.0).rgb;
            // If occluded by foreground ground/trees, step gently upward to sample the matching horizon sky (never dark zenith!).
            for (int k = 1; k <= 2; k++) {
                float tryY = uv.y - float(k) * 0.09;
                if (tryY < 0.01) break;
                ivec2 upPx = ivec2(clamp(uv.x, 0.01, 0.99) * float(sz.x), tryY * float(sz.y));
                if (texelFetch(u_SceneDepth, upPx, 0).r <= 0.0)
                    return textureLod(u_Before, vec2(clamp(uv.x, 0.01, 0.99), tryY), 0.0).rgb;
            }
        }
        // If current screen pixel itself is sky, use its exact atmospheric color to avoid any horizon/zenith ring!
        ivec2 curPx = clamp(ivec2(inUV * vec2(sz)), ivec2(0), sz - ivec2(1));
        if (texelFetch(u_SceneDepth, curPx, 0).r <= 0.0)
            return textureLod(u_Before, inUV, 0.0).rgb;
        // Otherwise probe gently upward from inUV to find horizon sky.
        for (int k = 1; k <= 2; k++) {
            float tryY = inUV.y - float(k) * 0.14;
            if (tryY < 0.01) break;
            ivec2 skyPx = ivec2(clamp(inUV.x, 0.01, 0.99) * float(sz.x), tryY * float(sz.y));
            if (texelFetch(u_SceneDepth, skyPx, 0).r <= 0.0)
                return textureLod(u_Before, vec2(clamp(inUV.x, 0.01, 0.99), tryY), 0.0).rgb;
        }
    }
    SideLighting sl = holes[pc.at.x].sides[sideIdx];
    // Align sky horizon to the planet's actual radial up vector (fixes 90-degree vertical sky cutoff near planet equators!).
    vec3 axis = dot(sl.skyAxis.xyz, sl.skyAxis.xyz) > 1e-4 ? normalize(sl.skyAxis.xyz) : vec3(0.0, 1.0, 0.0);
    float elev = dot(worldDir, axis);
    float above = smoothstep(-0.03, 0.03, elev);
    vec3 upper = mix(sl.skyLevel.rgb, sl.skyUp.rgb, sqrt(max(elev, 0.0)));
    vec3 sky = mix(sl.skyDown.rgb, upper, above);
    return sky * exposure * 0.65;
}

// Fast hardware opaque shadow ray (early-out on first hit, zero glass candidate loop — ~3-4x faster for fullscreen inside-throat pixels!).
float ShadowFast(vec3 from, float near, vec3 dir, float far) {
    if (far <= near) return 1.0;
    rayQueryEXT q;
    rayQueryInitializeEXT(q, u_Scene, gl_RayFlagsOpaqueEXT | gl_RayFlagsTerminateOnFirstHitEXT, 0xFF, from, near, dir, far);
    while (rayQueryProceedEXT(q)) {}
    return rayQueryGetIntersectionTypeEXT(q, true) == gl_RayQueryCommittedIntersectionNoneEXT ? 1.0 : 0.0;
}

vec3 ShadeHit(int sideIdx, bool inThroat, bool inside, vec3 hitPos, vec3 rayDir, float hitPathDist, Hit hit) {
    SideLighting sl = holes[pc.at.x].sides[sideIdx];
    float exposure = holes[pc.at.x].up.w;
    vec3 N = hit.normal;
    vec3 V = -rayDir;
    float NdotV = max(dot(N, V), 0.0);

    float roughness = max(hit.roughness, 0.04);
    roughness = mix(roughness, 1.0, hit.viewRoughness * (1.0 - NdotV) * (1.0 - NdotV));
    float specular = hit.specular;
    float shininess = clamp(2.0 / (roughness * roughness * roughness * roughness) - 2.0, 1.0, 2048.0);
    // Match SurfaceLighting.yml material classes: 1=Flesh (SSS wrap), 2=Metal (metallic F0 + 0.3 diffuse), 14=Water
    bool isMetal = hit.materialId == 2u;
    bool isFlesh = hit.materialId == 1u;
    float diffuseWeight = isMetal ? mix(1.0, 0.3, clamp(specular, 0.0, 1.0)) : 1.0;
    vec3 F0 = isMetal ? hit.color * specular : vec3(0.08 * specular);
    float wrap = isFlesh ? hit.translucency * 0.6 : 0.0;
    vec3 scatterCol = isFlesh ? vec3(1.0, 0.32, 0.22) : vec3(0.0);

    // Distance-and-angle-scaled shadow ray bias matching deferred_lighting.frag (prevents black self-shadowing acne on far desert terrain!)
    float distBias = max(1.0, hitPathDist * 0.05);
    float angleBias = 1.0 + (1.0 - NdotV) * 2.0;
    float normalCoeff = 0.05 * distBias * angleBias;
    float dirCoeff = 0.02 * distBias;

    // BounceLight GI probe lookup + ambient fallback + linear emissive glow (hit.glow is already decoded linear radiance: 0 = no glow!)
    int probeSide = inThroat ? -1 : int(sl.skyDown.w);
    vec3 bounced = vec3(0.0);
    float known = probeSide >= 0 ? ProbeLightOn(probeSide, hitPos, N, bounced) : 0.0;
    // In throat space, use neutral warm-cool ambient scaled by hemisphere (avoid flat grey wash)
    vec3 baseAmbient = inThroat ? (holes[pc.at.x].throatAmbient.rgb * mix(0.45, 0.95, clamp(N.y * 0.5 + 0.5, 0.0, 1.0))) : sl.ambient.rgb;
    vec3 light = hit.color * (mix(baseAmbient, bounced / PI, known) * diffuseWeight + hit.glow);

    bool traces = sl.ambient.w > 0.5;
    int lightCount = int(sl.skyUp.w);
    // Cap shadow-traced direct lights to the primary 2 and always use fast opaque early-out rays (removes glass.glsl VGPR bloat!).
    int maxShadowLights = min(lightCount, 2);
    for (int i = 0; i < lightCount; i++) {
        FarLight lamp = sl.lights[i];
        vec3 L = -lamp.direction.xyz;
        float far = 2000.0, strength = 1.0;
        if (lamp.place.w > 0.5) {
            L = lamp.place.xyz - hitPos;
            far = length(L);
            L /= max(far, 1e-4);
            strength = RangeFalloff(far, lamp.direction.w);
            if (lamp.place.w > 1.5) strength *= smoothstep(lamp.cone.y, lamp.cone.x, dot(-L, lamp.direction.xyz));
        }
        float NdotLRaw = dot(N, L);
        float NdotL = max(NdotLRaw, 0.0);
        float wrapped = wrap > 0.0 ? max((NdotLRaw + wrap) / (1.0 + wrap), 0.0) : NdotL;
        if (wrapped <= 0.0 || strength <= 1e-4) continue;
        vec3 shadowFrom = hitPos + N * normalCoeff + L * dirCoeff;
        vec3 arrives = vec3(1.0);
        if (traces && i < maxShadowLights) {
            float shadowDist = max(far - dirCoeff * 2.0, 0.0);
            arrives = vec3(ShadowFast(shadowFrom, 0.001, L, shadowDist));
        }
        if (max(arrives.r, max(arrives.g, arrives.b)) <= 1e-4) continue;

        vec3 H = normalize(L + V);
        float spec = pow(max(dot(N, H), 0.0), shininess) * (shininess + 8.0) / 25.1327;
        float fres = pow(1.0 - max(dot(V, H), 0.0), 5.0);
        vec3 F = F0 + (vec3(1.0) - F0) * fres;
        // Match deferred_lighting.frag atmospheric transmittance on directional sunlight (~0.75 at midday)
        float airShare = lamp.place.w < 0.5 ? 0.75 : 1.0;
        vec3 diff = (vec3(NdotL) + max(wrapped - NdotL, 0.0) * scatterCol) * diffuseWeight;
        light += (hit.color * diff + F * (spec * NdotL)) * lamp.color.rgb * (strength * airShare) * arrives;
    }

    vec3 lit = light * exposure;
    // Environment & sky Fresnel reflection for water AND metallic/glossy TLAS surfaces
    vec3 reflDir = reflect(-V, N);
    if (hit.water) {
        float fresnel = 0.04 + 0.96 * pow(1.0 - NdotV, 4.0);
        lit = mix(lit, SkyColor(sideIdx, reflDir, inThroat, inside), fresnel * 0.78);
    } else if (dot(F0, vec3(1.0)) > 1e-4 && roughness < 0.80) {
        float gloss = 1.0 - roughness;
        vec3 Fenv = F0 + (max(vec3(gloss), F0) - F0) * pow(1.0 - NdotV, 5.0);
        vec3 envRefl = mix(baseAmbient * exposure, SkyColor(sideIdx, reflDir, inThroat, inside), gloss * gloss);
        lit += Fenv * envRefl * (gloss * gloss);
    }
    return lit;
}

// Fast single-query TLAS hit record (defers heavy HitOf / triplanar noise evaluation until AFTER the RK4 loop
// finishes, cutting fragment shader register pressure & GPU time by ~6-8x!).
struct RawHit {
    uint thing;
    uint tri;
    vec2 bary;
    mat4x3 toObject;
};

// Fast single straight segment ray query against TLAS (zero HitOf inlining inside the RK4 loop!).
bool TraceSegment(vec3 segFrom, vec3 segDir, float segLen, float tMin, out vec3 hitPos, out vec3 outDir, out RawHit raw) {
    if (segLen <= tMin) return false;
    rayQueryEXT q;
    rayQueryInitializeEXT(q, u_Scene, gl_RayFlagsOpaqueEXT, 0xFF, segFrom, tMin, segDir, segLen);
    while (rayQueryProceedEXT(q)) {}
    if (rayQueryGetIntersectionTypeEXT(q, true) != gl_RayQueryCommittedIntersectionTriangleEXT) return false;
    float t = rayQueryGetIntersectionTEXT(q, true);
    hitPos = segFrom + segDir * t;
    outDir = segDir;
    raw.thing = uint(rayQueryGetIntersectionInstanceCustomIndexEXT(q, true));
    raw.tri = uint(rayQueryGetIntersectionPrimitiveIndexEXT(q, true));
    raw.bary = rayQueryGetIntersectionBarycentricsEXT(q, true);
    raw.toObject = rayQueryGetIntersectionWorldToObjectEXT(q, true);
    return true;
}

vec3 WorldInRegion(Hole hole, int region, float a, float r, float l, vec3 nLocal) {
    if (region == 1) return PointInNear(hole.nearCenter.xyz, hole.nearFacing, r, nLocal);
    if (region == -1) return PointInFar(hole.farCenter.xyz, hole.farFacing, r, nLocal);
    return PointInThroat(hole.throatCenter.xyz, hole.throatCenter.w, hole.throat.w, a, l, nLocal);
}

// Trace a segment in Near/Far/Throat space, cleanly splitting across the periodic +/-PI*a seam inside the throat!
bool TraceRegionSeg(Hole hole, int region, float a, vec3 p0, vec3 p1, float tMin, out vec3 hitPos, out vec3 outDir, out RawHit raw) {
    vec3 d = p1 - p0;
    if (region != 0) {
        float len = length(d);
        return len > max(tMin, 1e-4) && TraceSegment(p0, d / len, len, tMin, hitPos, outDir, raw);
    }
    float once = 2.0 * PI * a;
    float halfOnce = PI * a;
    if (abs(d.x) <= halfOnce) {
        float len = length(d);
        return len > max(tMin, 1e-4) && TraceSegment(p0, d / len, len, tMin, hitPos, outDir, raw);
    }
    // Wrapped across the periodic +/-PI*a throat seam: trace both sub-segments seamlessly with zero crack!
    float shift = d.x > halfOnce ? -once : once;
    vec3 dWrap = vec3(d.x + shift, d.y, d.z);
    float totalLen = length(dWrap);
    if (totalLen <= 1e-4) return false;
    float seamX = hole.throatCenter.x + (dWrap.x > 0.0 ? halfOnce : -halfOnce);
    float tSeam = clamp((seamX - p0.x) / (abs(dWrap.x) > 1e-5 ? dWrap.x : 1e-5), 0.0, 1.0);
    vec3 dir = dWrap / totalLen;
    float len1 = totalLen * tSeam;
    if (len1 > max(tMin, 1e-4) && TraceSegment(p0, dir, len1, tMin, hitPos, outDir, raw)) return true;
    vec3 pMid = p1 - dWrap * (1.0 - tSeam);
    float len2 = totalLen * (1.0 - tSeam);
    return len2 > 1e-4 && TraceSegment(pMid, dir, len2, 0.001, hitPos, outDir, raw);
}

void main() {
    Hole hole = holes[pc.at.x];
    bool halfRes = pc.at.y != 0;
    vec4 throat = hole.throat;
    vec4 lens = hole.lens;
    bool inside = throat.y > 0.5;
    float a = hole.nearCenter.w;
    float L = throat.x;
    float h = L * 0.5;
    // Compact Morris-Thorne / Ellis throat flare (M ~ 0.42 * a * bend): matches Wormhole4D.Flare()!
    float M = max(a * 0.05, a * clamp(lens.x * 0.42, 0.05, 1.5));
    float flipSign = throat.w;

    vec2 ndc = inUV * 2.0 - 1.0;
    vec3 camFwd = hole.forward.xyz;
    vec3 rayWorld = normalize(camFwd + hole.right.xyz * ndc.x - hole.up.xyz * ndc.y);
    float rayFwd = max(dot(rayWorld, camFwd), 1e-4);
    ivec2 depthSize = textureSize(u_SceneDepth, 0);
    float sceneDist;
    if (halfRes) {
        // Use the farthest depth in the 2x2 full-res quad so border pixels behind a foreground silhouette still trace cleanly;
        // wormhole_upsample.frag performs exact full-res depth rejection for razor-sharp foreground hands/weapons!
        ivec2 basePx = clamp(ivec2(inUV * vec2(depthSize)) & ~1, ivec2(0), max(depthSize - ivec2(2), ivec2(0)));
        float d0 = SceneDepth(basePx);
        float d1 = SceneDepth(min(basePx + ivec2(1, 0), depthSize - ivec2(1)));
        float d2 = SceneDepth(min(basePx + ivec2(0, 1), depthSize - ivec2(1)));
        float d3 = SceneDepth(min(basePx + ivec2(1, 1), depthSize - ivec2(1)));
        sceneDist = max(max(d0, d1), max(d2, d3)) / rayFwd;
    } else {
        ivec2 px = clamp(ivec2(inUV * vec2(depthSize)), ivec2(0), depthSize - ivec2(1));
        sceneDist = SceneDepth(px) / rayFwd;
    }

    // =========================================================================
    // Initialize 4D Geodesic State (l, vl, phi, B, n0, t0)
    // =========================================================================
    float l = 0.0, vl = 0.0, phi = 0.0, B = 0.0;
    vec3 n0 = vec3(0.0, 0.0, 1.0), t0 = vec3(1.0, 0.0, 0.0);
    float outerFade = 1.0;
    // Wide enough that geodesic deflection at the outer rim is < 1 deg -> zero ghosting when blending to flat space!
    float lensMaxR = a * clamp(lens.z, 3.0, 3.8);
    float rStart = a;
    bool nearCameraStart = inside;

    if (inside) {
        // Inside the curved 4D throat: trace 4D geodesics across ALL 360 degrees (never drop throat geometry to unbent G-buffer!)
        // so throat walls/objects wrap periodically and meet both universes seamlessly!
        vec3 eye = hole.eye.xyz; // (side, up, depth)
        float around = eye.x / a + PI * 0.5;
        float elev = clamp(eye.y / a - hole.throatCenter.w, -1.55, 1.55);
        n0 = vec3(sin(around) * cos(elev), sin(elev), cos(around) * cos(elev));
        vec3 rightT = vec3(cos(around), 0.0, -sin(around));
        vec3 upT = vec3(-sin(around) * sin(elev), cos(elev), -cos(around) * sin(elev));
        vec3 localRay = vec3(rayWorld.x * flipSign, rayWorld.y, rayWorld.z * flipSign);
        // l = h - Depth = off.z * flipSign, so dl/ds = +localRay.z (-1 going toward Far, +1 going toward Near).
        vl = localRay.z;
        vec3 tang = rightT * localRay.x + upT * localRay.y;
        float vPerp = length(tang);
        t0 = vPerp > 1e-5 ? tang / vPerp : normalize(cross(n0, abs(n0.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
        B = a * vPerp;
        l = h - eye.z;
        rStart = a;
    } else {
        vec3 toMouth = hole.nearCenter.xyz - hole.cameraWorld.xyz;
        float camDist = length(toMouth);
        float toward = dot(toMouth, rayWorld);

        // If camera is outside the 4D curvature zone and looking away, skip immediately!
        if (camDist >= lensMaxR && toward <= 0.0) { if (halfRes) { out_Color = vec4(0.0); return; } discard; }

        // Closest approach of straight ray to mouth center
        float pastSq = max(0.0, camDist * camDist - max(toward, 0.0) * max(toward, 0.0));
        float past = sqrt(pastSq);

        // Fast reject outside the 4D curvature zone!
        if (past >= lensMaxR) { if (halfRes) { out_Color = vec4(0.0); return; } discard; }

        // Entry distance into the 4D curvature sphere r = lensMaxR (0 if camera is already inside it).
        float entryDist = camDist > lensMaxR
            ? max(0.0, toward - sqrt(max(0.0, lensMaxR * lensMaxR - pastSq)))
            : 0.0;

        // Flat-space objects strictly in front of the 4D curvature sphere occlude cleanly with zero ray-tracing cost.
        if (entryDist > 0.0 && sceneDist < entryDist) { if (halfRes) { out_Color = vec4(0.0); return; } discard; }

        // Zero double-vision ghosting! Keep outerFade = 1.0 across the curved core (0..0.84*lensMaxR),
        // and only feather across the outermost 16% rim where bent ray == unbent ray (< 1 deg deflection).
        if (past > a) {
            outerFade = 1.0 - smoothstep(0.84, 1.0, past / lensMaxR);
            if (outerFade <= 0.002) { if (halfRes) { out_Color = vec4(0.0); return; } discard; }
        }

        // Convert camera position & ray into Near mouth local 4D coordinates
        vec3 camRelLocal = TurnInv(hole.nearFacing, -toMouth);
        vec3 dirLocal = TurnInv(hole.nearFacing, rayWorld);
        rStart = max(camDist, a + 1e-4);
        n0 = camRelLocal / max(camDist, 1e-5);
        vl = dot(dirLocal, n0);
        vec3 tang = dirLocal - n0 * vl;
        float vPerp = length(tang);
        t0 = vPerp > 1e-5 ? tang / vPerp : normalize(cross(n0, abs(n0.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
        B = rStart * vPerp;
        l = ProperFromRadius(rStart, a, h, M);

        // Fast-forward straight through flat space to r = lensMaxR (sceneDist >= entryDist already verified!).
        if (entryDist > 0.05 && vl < 0.0) {
            vec3 pJump = camRelLocal + dirLocal * entryDist;
            float rJ = max(length(pJump), a + 1e-4);
            n0 = pJump / rJ;
            vl = dot(dirLocal, n0);
            tang = dirLocal - n0 * vl;
            vPerp = length(tang);
            t0 = vPerp > 1e-5 ? tang / vPerp : t0;
            B = rJ * vPerp;
            l = ProperFromRadius(rJ, a, h, M);
            rStart = rJ;
            nearCameraStart = false;
        } else {
            nearCameraStart = true;
        }
    }

    // =========================================================================
    // 4D Curved-Space Geodesic Integration + Live TLAS Segment Tracing
    // =========================================================================
    float rFlat = max(lensMaxR * 0.85, rStart + a * 0.25);
    bool hasThroat = hole.cameraWorld.w > 0.5 && L > 0.001;
    bool throatHasMeshes = hasThroat && hole.throatAmbient.w > 0.5;
    float maxOrbit = lens.w + 3.5;
    float totalAngle = 0.0;

    // Starting 3D point of the first chord segment
    int prevRegion = (hasThroat && abs(l) <= h) ? 0 : (l >= 0.0 ? 1 : -1); // 1=Near, 0=Throat, -1=Far
    vec3 prevWorld = inside
        ? hole.cameraWorld.xyz
        : WorldInRegion(hole, prevRegion, a, RadiusAt(l, a, h, M), l, n0);

    vec3 segStartWorld = prevWorld;
    int segStartRegion = prevRegion;
    float segAngle = 0.0;
    int segAccum = 0;
    float segStartTMin = nearCameraStart ? 0.04 : 0.001;

    const int MAX_STEPS = 16;
    bool hitSurface = false;
    vec3 hitPos = vec3(0.0), hitDir = rayWorld;
    RawHit rawHit;
    int hitRegion = prevRegion;
    float pathDist = inside ? 0.0 : max(0.0, length(hole.nearCenter.xyz - hole.cameraWorld.xyz) - rStart);

    // Analytic exact throat traversal: inside |l| <= h, r(l) = a is constant (r' = 0), so vl and dphi/ds = B/a^2 are
    // exact constants! Empty throats jump straight to the exit mouth in 0 raycasts; occupied throats trace <= 4 coarse exact chords.
    if (prevRegion == 0) {
        float invA2 = 1.0 / max(a * a, 1e-6);
        float dPhiPerS = B * invA2;
        if (abs(vl) <= 1e-4) {
            // Equatorial orbit trapped forever inside the throat cylinder
            if (throatHasMeshes) {
                float dsChord = min(0.45 / max(dPhiPerS, 1e-4), 1.6 * a);
                for (int tc = 0; tc < 4; tc++) {
                    phi += dPhiPerS * dsChord;
                    totalAngle += abs(dPhiPerS * dsChord);
                    pathDist += dsChord;
                    vec3 nNext = normalize(n0 * cos(phi) + t0 * sin(phi));
                    vec3 nextWorld = PointInThroat(hole.throatCenter.xyz, hole.throatCenter.w, flipSign, a, l, nNext);
                    if (TraceRegionSeg(hole, 0, a, prevWorld, nextWorld, segStartTMin, hitPos, hitDir, rawHit)) {
                        hitSurface = true;
                        hitRegion = 0;
                        break;
                    }
                    prevWorld = nextWorld;
                    segStartTMin = 0.001;
                    if (totalAngle > maxOrbit) break;
                }
            }
            if (!hitSurface) totalAngle = maxOrbit + 1.0; // dark horizon
        } else {
            float lExit = vl > 0.0 ? h : -h;
            float dsTotal = max(0.0, (lExit - l) / vl);
            float dPhiTotal = dPhiPerS * dsTotal;
            if (!throatHasMeshes) {
                // Empty throat: zero TLAS raycasts! Jump analytically straight to the Near/Far mouth lip.
                if (totalAngle + abs(dPhiTotal) > maxOrbit) {
                    totalAngle = maxOrbit + 1.0;
                } else {
                    phi += dPhiTotal;
                    totalAngle += abs(dPhiTotal);
                    pathDist += dsTotal;
                    l = lExit + (vl > 0.0 ? 1e-4 : -1e-4);
                    prevRegion = vl > 0.0 ? 1 : -1;
                    vec3 nExit = normalize(n0 * cos(phi) + t0 * sin(phi));
                    prevWorld = WorldInRegion(hole, prevRegion, a, a, lExit, nExit);
                    segStartWorld = prevWorld;
                    segStartRegion = prevRegion;
                    segStartTMin = 0.001;
                }
            } else {
                // Occupied throat: trace exact analytic helix in coarse ~24 deg chords (max 4 chords!).
                float dsMax = min(dsTotal, (maxOrbit - totalAngle) / max(dPhiPerS, 1e-4));
                int chords = clamp(int(ceil(max(abs(dPhiPerS * dsMax) / 0.42, dsMax / max(2.0 * a, 0.6)))), 1, 4);
                float dsChord = dsMax / float(chords);
                bool reachedExit = (dsMax >= dsTotal - 1e-4);
                for (int tc = 0; tc < chords; tc++) {
                    bool last = (tc == chords - 1);
                    float stepDs = (last && reachedExit) ? max(0.0, (lExit - l) / vl) : dsChord;
                    l = (last && reachedExit) ? lExit : (l + vl * stepDs);
                    phi += dPhiPerS * stepDs;
                    totalAngle += abs(dPhiPerS * stepDs);
                    pathDist += stepDs;
                    vec3 nNext = normalize(n0 * cos(phi) + t0 * sin(phi));
                    vec3 nextWorld = PointInThroat(hole.throatCenter.xyz, hole.throatCenter.w, flipSign, a, l, nNext);
                    if (TraceRegionSeg(hole, 0, a, prevWorld, nextWorld, segStartTMin, hitPos, hitDir, rawHit)) {
                        hitSurface = true;
                        hitRegion = 0;
                        break;
                    }
                    prevWorld = nextWorld;
                    segStartTMin = 0.001;
                }
                if (!hitSurface) {
                    if (reachedExit) {
                        l = lExit + (vl > 0.0 ? 1e-4 : -1e-4);
                        prevRegion = vl > 0.0 ? 1 : -1;
                        vec3 nExit = normalize(n0 * cos(phi) + t0 * sin(phi));
                        prevWorld = WorldInRegion(hole, prevRegion, a, a, lExit, nExit);
                        segStartWorld = prevWorld;
                        segStartRegion = prevRegion;
                    } else {
                        totalAngle = maxOrbit + 1.0;
                    }
                }
            }
        }
    }

    for (int step = 0; !hitSurface && totalAngle <= maxOrbit && step < MAX_STEPS; step++) {
        // Adaptive step size: smooth across the curved 4D flare, larger as space flattens
        float distFromThroat = max(0.0, abs(l) - h);
        float ds = clamp(0.28 * a + 0.30 * distFromThroat, 0.11 * a, 2.2 * a);
        if (hasThroat && distFromThroat < 0.35 * a) ds = min(ds, max(0.09 * a, h * 0.7));

        float prevL = l;
        float prevPhi = phi;
        StepRK4(l, vl, phi, B, ds, a, h, M);
        float dPhi = abs(phi - prevPhi);
        totalAngle += dPhi;
        segAngle += dPhi;
        segAccum++;
        pathDist += ds;

        float rNext = RadiusAt(l, a, h, M);
        vec3 nNext = normalize(n0 * cos(phi) + t0 * sin(phi));
        int nextRegion = (hasThroat && abs(l) <= h) ? 0 : (l >= 0.0 ? 1 : -1);
        bool escaping = (nextRegion != 0 && l * vl > 0.0 && rNext > rFlat);

        if (nextRegion == segStartRegion) {
            // Coalesce RK4 steps into one TLAS chord until bend >= ~17 deg, 7 steps accumulated, or escaping flat zone!
            bool flushSeg = escaping || segAngle >= 0.30 || segAccum >= (nextRegion == 0 ? 4 : 7) || step == MAX_STEPS - 1;
            if (flushSeg) {
                vec3 nextWorld = WorldInRegion(hole, nextRegion, a, rNext, l, nNext);
                if (nextRegion != 0 || throatHasMeshes) {
                    if (TraceRegionSeg(hole, nextRegion, a, segStartWorld, nextWorld, segStartTMin, hitPos, hitDir, rawHit)) {
                        hitSurface = true;
                        hitRegion = nextRegion;
                        break;
                    }
                }
                prevWorld = nextWorld;
                segStartWorld = nextWorld;
                segAngle = 0.0;
                segAccum = 0;
                segStartTMin = 0.001;
            }
        } else {
            // Exact mouth-boundary crossing (l = +h, -h, or 0): trace pre-crossing and jump across empty throats analytically!
            int sumReg = segStartRegion + nextRegion;
            float lCross = sumReg > 0 ? h : (sumReg < 0 ? -h : 0.0);
            float dl = l - prevL;
            float tCross = abs(dl) > 1e-6 ? clamp((lCross - prevL) / dl, 0.0, 1.0) : 0.5;
            float phiCross = mix(prevPhi, phi, tCross);
            vec3 nCross = normalize(n0 * cos(phiCross) + t0 * sin(phiCross));

            vec3 crossPre = WorldInRegion(hole, segStartRegion, a, a, lCross, nCross);
            if (segStartRegion != 0 || throatHasMeshes) {
                if (TraceRegionSeg(hole, segStartRegion, a, segStartWorld, crossPre, segStartTMin, hitPos, hitDir, rawHit)) {
                    hitSurface = true;
                    hitRegion = segStartRegion;
                    break;
                }
            }

            // If entering an empty throat from Near/Far space, leap analytically across the throat in 0 raycasts!
            if (nextRegion == 0 && !throatHasMeshes && abs(vl) > 1e-4) {
                float lOut = vl > 0.0 ? h : -h;
                float dsLeap = max(0.0, (lOut - lCross) / vl);
                float dPhiLeap = (B / max(a * a, 1e-6)) * dsLeap;
                phi = phiCross + dPhiLeap;
                totalAngle += abs(dPhiLeap);
                pathDist += dsLeap;
                l = lOut + (vl > 0.0 ? 1e-4 : -1e-4);
                nextRegion = vl > 0.0 ? 1 : -1;
                vec3 nOut = normalize(n0 * cos(phi) + t0 * sin(phi));
                vec3 outWorld = WorldInRegion(hole, nextRegion, a, a, lOut, nOut);
                prevWorld = outWorld;
                segStartWorld = outWorld;
                segStartRegion = nextRegion;
                segAngle = 0.0;
                segAccum = 0;
                segStartTMin = 0.001;
                prevRegion = nextRegion;
                continue;
            }

            vec3 crossPost = WorldInRegion(hole, nextRegion, a, a, lCross, nCross);
            vec3 nextWorld = WorldInRegion(hole, nextRegion, a, rNext, l, nNext);
            if (nextRegion != 0 || throatHasMeshes) {
                if (TraceRegionSeg(hole, nextRegion, a, crossPost, nextWorld, 0.001, hitPos, hitDir, rawHit)) {
                    hitSurface = true;
                    hitRegion = nextRegion;
                    break;
                }
            }
            prevWorld = nextWorld;
            segStartWorld = nextWorld;
            segStartRegion = nextRegion;
            segAngle = 0.0;
            segAccum = 0;
            segStartTMin = 0.001;
        }

        prevRegion = nextRegion;

        // Photon trapped orbiting the throat ring fades smoothly (Einstein ring horizon)
        if (totalAngle > maxOrbit) break;

        // Escaped the 4D curvature zone heading outward into asymptotically flat 3D space!
        if (escaping) {
            float rp = RadiusDeriv(l, h, M);
            float drds = rp * vl;
            float dphids = B / (rNext * rNext);
            vec3 tNext = normalize(-n0 * sin(phi) + t0 * cos(phi));
            vec3 localExitDir = normalize(nNext * drds + tNext * (rNext * dphids));
            vec3 worldExitDir = nextRegion == 1
                ? Turn(hole.nearFacing, localExitDir)
                : Turn(hole.farFacing, vec3(localExitDir.x, localExitDir.y, -localExitDir.z));

            if (TraceSegment(prevWorld, worldExitDir, WORMHOLE_FAR, 0.001, hitPos, hitDir, rawHit)) {
                hitSurface = true;
                hitRegion = nextRegion;
                pathDist += length(hitPos - prevWorld);
            } else {
                hitDir = worldExitDir;
                hitRegion = nextRegion;
            }
            break;
        }
    }

    // If loop ended mid-flight (grazing orbit or long shallow spiral inside throat), resolve exact exit!
    if (!hitSurface && totalAngle <= maxOrbit) {
        // Inside constant-radius throat (r = a, vl = const), analytically advance to l = +/-h so shallow rays NEVER turn into flat grey!
        if (prevRegion == 0 && abs(vl) > 1e-4) {
            float lExit = vl > 0.0 ? h : -h;
            float dsExit = max(0.0, (lExit - l) / vl);
            float dPhiExit = (B / (a * a)) * dsExit;
            phi += dPhiExit;
            totalAngle += abs(dPhiExit);
            pathDist += dsExit;
            l = lExit;
            prevRegion = vl > 0.0 ? 1 : -1;
            vec3 nExit = normalize(n0 * cos(phi) + t0 * sin(phi));
            prevWorld = WorldInRegion(hole, prevRegion, a, a, lExit, nExit);
        }
        float rEnd = RadiusAt(l, a, h, M);
        float rp = RadiusDeriv(l, h, M);
        vec3 nEnd = normalize(n0 * cos(phi) + t0 * sin(phi));
        vec3 tEnd = normalize(-n0 * sin(phi) + t0 * cos(phi));
        vec3 localExitDir = normalize(nEnd * (rp * vl) + tEnd * (B / max(rEnd, 1e-4)));
        vec3 worldExitDir = prevRegion == 1
            ? Turn(hole.nearFacing, localExitDir)
            : Turn(hole.farFacing, vec3(localExitDir.x, localExitDir.y, -localExitDir.z));
        if (prevRegion != 0 && TraceSegment(prevWorld, worldExitDir, WORMHOLE_FAR, 0.001, hitPos, hitDir, rawHit)) {
            hitSurface = true;
            hitRegion = prevRegion;
            pathDist += length(hitPos - prevWorld);
        } else {
            hitDir = worldExitDir;
            hitRegion = prevRegion;
        }
    }

    // Fade photons that orbited the throat ring past fadeAfter radians
    float kept = exp(-max(totalAngle - lens.w, 0.0) * 0.45);
    int sideIdx = hitRegion == -1 ? FAR_SIDE : NEAR_SIDE;
    bool inThroatHit = hitRegion == 0;

    vec3 color;
    if (hitSurface) {
        // Seamless hybrid reprojection: for Near-side hits that are directly visible in the live deferred HDR buffer,
        // sample u_Before at the exact 4D-bent hit position (skips HitOf + ShadeHit completely!)
        bool reusedScreen = false;
        if (hitRegion == 1 && !inside) {
            vec3 toHit = hitPos - hole.cameraWorld.xyz;
            float hitDist = length(toHit);
            vec2 hitNdc = InPicture(toHit);
            if (max(abs(hitNdc.x), abs(hitNdc.y)) < 0.992 && hitDist > 0.1) {
                vec2 hitUv = hitNdc * 0.5 + 0.5;
                ivec2 sz = textureSize(u_SceneDepth, 0);
                ivec2 hitPx = clamp(ivec2(hitUv * vec2(sz)), ivec2(0), sz - ivec2(1));
                vec3 hitCamDir = toHit / hitDist;
                float gbufDist = SceneDepth(hitPx) / max(dot(hitCamDir, camFwd), 1e-4);
                if (abs(gbufDist - hitDist) < 0.35 + 0.045 * hitDist) {
                    color = textureLod(u_Before, hitUv, 0.0).rgb;
                    reusedScreen = true;
                }
            }
        }
        if (!reusedScreen) {
            Hit hitData = HitOf(rawHit.thing, rawHit.tri, rawHit.bary, rawHit.toObject, hitDir, hitPos);
            color = ShadeHit(sideIdx, inThroatHit, inside, hitPos, hitDir, pathDist, hitData);
        }
    } else {
        color = SkyColor(sideIdx, hitDir, inThroatHit, inside);
    }
    color *= kept;

    if (any(isnan(color)) || any(isinf(color))) color = vec3(0.0);
    color = clamp(color, vec3(0.0), vec3(60000.0));

    if (halfRes) {
        // Premultiplied output for exact bilinear upsampling + full-res foreground depth rejection in wormhole_upsample.frag.
        float alpha = inside ? 1.0 : outerFade;
        out_Color = vec4(color * alpha, alpha);
        return;
    }

    // Seamless blend at the very outer rim of the 4D curvature zone (deflection < 1 deg)
    if (!inside && outerFade < 0.999) {
        vec3 orig = textureLod(u_Before, inUV, 0.0).rgb;
        color = mix(orig, color, outerFade);
    }

    out_Color = vec4(color, 1.0);
}
