#version 450

layout(set = 0, binding = 1) uniform sampler2DArray u_Albedo;
layout(set = 0, binding = 2) uniform sampler2DArray u_NormalHeight;

layout(push_constant) uniform FoliagePush {
    mat4 viewProj;
    vec4 windTime;      // x = time, y = windStrength, z = windFlutter, w = alphaCutoff
    vec4 matParams;     // x = roughness, y = materialId / 255.0, z = flags (bit0=isLeaf, bit1=hasNormal, bit2=hasHeight, bit3=spom), w = pomDepth
    vec4 tintCurv;      // rgb = submesh tint, w = silhouetteCurvature
    vec4 actorPush;     // xyz = actor pos relative to camera, w = push radius
} pc;

layout(location = 0) in vec3 v_RelPos;
layout(location = 1) in vec3 v_Normal;
layout(location = 2) in vec2 v_UV;
layout(location = 3) in vec4 v_TintAO;
layout(location = 4) flat in vec2 v_FadeDist;

layout(location = 0) out vec4 out_RT0; // RGB: albedo, A: glow (1 = no glow)
layout(location = 1) out vec4 out_RT1; // RGB: encoded normal, A: view-dependent roughness
layout(location = 2) out vec4 out_RT2; // R: roughness, G: specular, B: materialID, A: SSS translucency

#include "pom.glsl"

// 4x4 Bayer threshold for seamless LOD0 <-> Impostor cross-fade without alpha blending artifacts
float bayer4(ivec2 p) {
    const float m[16] = float[16](
        0.0/16.0,  8.0/16.0,  2.0/16.0, 10.0/16.0,
       12.0/16.0,  4.0/16.0, 14.0/16.0,  6.0/16.0,
        3.0/16.0, 11.0/16.0,  1.0/16.0,  9.0/16.0,
       15.0/16.0,  7.0/16.0, 13.0/16.0,  5.0/16.0
    );
    return m[(p.y & 3) * 4 + (p.x & 3)];
}

void main() {
    float fade = v_TintAO.a;
    if (fade < 0.999) {
        float thresh = bayer4(ivec2(gl_FragCoord.xy));
        // Complementary Bayer mask: LOD0 and Impostor use opposite polarities so cross-fade never leaves holes!
        if (v_FadeDist.x > 0.5) {
            if (fade <= thresh) discard;
        } else {
            if (fade <= (1.0 - thresh)) discard;
        }
    }

    uint flags = uint(pc.matParams.z + 0.5);
    bool isLeaf = (flags & 1u) != 0u;
    bool hasNormal = (flags & 2u) != 0u;
    bool hasHeight = (flags & 4u) != 0u;
    bool useSpom = (flags & 8u) != 0u;

    vec3 N = normalize(v_Normal);
    // Keep thin double-sided leaf cards facing into the upper hemisphere (prevents backface RT shadow self-occlusion!)
    if (isLeaf && N.y < 0.0) N.y = -N.y;

    vec2 uv = v_UV;
    vec2 uvDx = dFdx(uv);
    vec2 uvDy = dFdy(uv);
    float pomCreviceAO = 1.0;

    // Compute cotangent TBN ONCE (shared by POM and normal mapping -> 2x fewer dFdx/dFdy/cross ops!)
    float dist = v_FadeDist.y;
    float pomFade = 1.0 - smoothstep(10.0, 24.0, dist);
    bool doPom = hasHeight && pc.matParams.w > 0.001 && pomFade > 0.01;
    mat3 TBN = mat3(1.0);
    if (doPom || hasNormal) {
        TBN = pomCotangentFrame(N, v_RelPos, uv);
    }

    // Close-range POM (bark furrows, rocky surfaces) & Curved Silhouette POM (sparse spherical boulders!)
    if (doPom) {
        vec3 V = normalize(-v_RelPos);
        vec3 viewTS = normalize(transpose(TBN) * V);
        float effDepth = pc.matParams.w * pomFade;
        float hitDepth = 0.0;

        if (useSpom) {
            vec2 spomUV;
            if (!spomCurvedArray(u_NormalHeight, 0.0, uv, uvDx, uvDy, viewTS, effDepth, pc.tintCurv.w * pomFade, 12, spomUV, hitDepth)) {
                discard; // Carved convex rock silhouette!
            }
            uv = spomUV;
        } else {
            uv = pomRaymarchArray(u_NormalHeight, 0.0, uv, uvDx, uvDy, viewTS, effDepth, 6, hitDepth);
        }
        pomCreviceAO = mix(1.0, isLeaf ? 0.72 : 0.52, hitDepth * 0.82 * pomFade);
    }

    vec4 tex = textureGrad(u_Albedo, vec3(uv, 0.0), uvDx, uvDy);
    if (isLeaf && tex.a < pc.windTime.w) discard;

    float barkHeight = 0.5;
    if (hasNormal) {
        vec4 nh = textureGrad(u_NormalHeight, vec3(uv, 0.0), uvDx, uvDy);
        vec3 tN = nh.xyz * 2.0 - 1.0;
        barkHeight = nh.a;
        N = normalize(TBN * tN);
    }

    vec3 albedo = clamp(tex.rgb * v_TintAO.rgb * pomCreviceAO, 0.0, 1.0);
    // Physical per-pixel micro-roughness:
    // - Opaque bark reads its authored 512x512 roughness packed in tex.a (velvety fissures ~0.95, weathered ridge crests ~0.62)
    // - Leaves derive waxy cuticle sheen (~0.36 on sunlit glossy leaf blades, rougher ~0.72 on veins & shadowed interiors)
    float roughness;
    if (isLeaf) {
        float leafLum = dot(tex.rgb, vec3(0.299, 0.587, 0.114));
        float waxy = smoothstep(0.14, 0.45, leafLum) * smoothstep(0.25, 0.85, v_TintAO.g);
        roughness = clamp(mix(pc.matParams.x, max(0.32, pc.matParams.x - 0.38), waxy), 0.28, 0.94);
    } else {
        // Legacy bark textures with tex.a == 1.0 fall back cleanly to height-modulated roughness; new 512x512 bark uses tex.a directly!
        float authoredR = tex.a < 0.995 ? tex.a : mix(min(0.97, pc.matParams.x + 0.08), max(0.64, pc.matParams.x - 0.18), barkHeight);
        roughness = clamp(authoredR, 0.25, 0.98);
    }
    float specular = isLeaf ? mix(0.18, 0.38, 1.0 - roughness) : mix(0.20, 0.46, 1.0 - roughness);
    float viewRoughness = isLeaf ? 0.35 : 0.0; // Velvet grazing roughness + signals canopy leaf to deferred RT mask
    float sss = isLeaf ? 0.62 : 0.0; // Drives warm-green subsurface backlighting via SurfaceLighting.yml row 13

    out_RT0 = vec4(albedo, 1.0);
    out_RT1 = vec4(N * 0.5 + 0.5, viewRoughness);
    out_RT2 = vec4(roughness, specular, pc.matParams.y, sss);
}
