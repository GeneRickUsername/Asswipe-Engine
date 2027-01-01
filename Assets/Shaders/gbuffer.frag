#version 450

layout(set = 0, binding = 0) uniform sampler2D u_AlbedoMap;
layout(set = 0, binding = 1) uniform sampler2D u_NormalMap;
layout(set = 0, binding = 2) uniform sampler2D u_BayerMatrixMap; // 8x8 Bayer Matrix

// -----------------------------------------------------------------------------
// Set 2: surface materials (bound once per frame for every batch, so instances keep sharing draw calls)
// -----------------------------------------------------------------------------
struct MaterialSlot {
    vec4 colorA;  // rgb: base colour
    vec4 colorB;  // rgb: where the detail texture's R mask is set
    vec4 colorC;  // rgb: where the detail texture's G mask is set
    vec4 params;  // x = dirty, y = damage, z = dirt, w = surface type
    vec4 extra;   // x = how much it glows, y = how glass bends light
};

layout(std430, set = 2, binding = 0) readonly buffer MaterialSlotBuffer {
    MaterialSlot materialSlots[];
};

// One layer per surface type, sampled on UV2. R = colour B mask, G = colour C mask, B = grain (0.5 neutral), A = roughness variation.
layout(set = 2, binding = 1) uniform sampler2DArray u_SurfaceDetail;
// Effect masks sampled on UV0. Layer 0 = dirt, layer 1 = damage.
layout(set = 2, binding = 2) uniform sampler2DArray u_EffectMasks;
// Per-body damage textures (BodyDamageTextures), one layer per body that was hit, sampled on UV0.
// R = damage (cuts, scratches), G = dirt, B = fluid amount (1 = a full film), A = fluid type (FLUID_*, as a byte).
// Blood running down the body (BloodFlowPass) is written straight into B and A. Layer 0 is blank and never read.
layout(set = 2, binding = 3) uniform sampler2DArray u_BodyDamage;
const uint FLUID_WATER = 1u, FLUID_BLOOD = 2u, FLUID_OTHER = 3u; // BodyDamageTextures.Fluid*

// Keep in step with SurfaceMaterial.cs
const uint SURFACE_FLESH   = 0u;
const uint SURFACE_METAL   = 1u;
const uint SURFACE_LEATHER = 2u;
const uint SURFACE_WOOD    = 3u;
const uint SURFACE_PLASTIC = 4u;
const uint SURFACE_GLASS   = 5u; // drawn by glass.frag instead
const uint SURFACE_PLASTER = 6u; // hand-troweled adobe / lime stucco (Kalkputz)
const uint SURFACE_STONE   = 7u; // quarry stone, cobbles, flagstones & clay tiles
const uint SURFACE_MUD     = 8u; // heavily trodden village mud & wet alley ruts
const uint SURFACE_COUNT   = 9u;

layout(location = 0) in vec3 v_WorldPos;
layout(location = 1) in vec3 v_Normal;
layout(location = 2) in vec2 v_UV;  // UV0
layout(location = 3) in vec4 v_Color; // vertex colour (imported meshes: white; map brushes: their colour)
layout(location = 4) in vec2 v_UV2;
layout(location = 5) flat in vec2 v_TriangleData;    // UV1: x = material slot, y = extra per-triangle data
layout(location = 6) flat in uint v_MaterialSlot;    // 1 + absolute index of the slot, 0 = none
layout(location = 7) flat in uint v_DamageLayer;     // 0 = no damage texture
layout(location = 8) flat in float v_Glow;           // of the whole thing

#include "glow.glsl"
#include "pom.glsl"

// RT Outputs
// MGSV / Fox Engine layout (see Assets/Prototypes/Materials/SurfaceLighting.yml). Specular colour, metalness, fresnel and
// the scattering colour are not stored: the lighting pass looks them up by material ID.
layout(location = 0) out vec4 out_RT0; // RGB: albedo, A: how much it glows (glow.glsl, 1 = not at all)
layout(location = 1) out vec4 out_RT1; // RGB: encoded normal, A: view-dependent roughness coefficient
layout(location = 2) out vec4 out_RT2; // R: roughness, G: specular, B: material ID, A: SSS translucency

layout(push_constant) uniform MaterialConstants {
    uint materialID;
    float roughness;
    float alphaCutoff;
} u_Material;

struct SurfaceResult {
    vec3 albedo;
    float roughness;
    float metallic;
    float specular;
};

float luminance(vec3 c) { return dot(c, vec3(0.2126, 0.7152, 0.0722)); }

// Mask that turns on as `amount` rises past (1 - mask): bright mask texels show the effect first.
float effectMask(float mask, float amount) {
    if (amount <= 0.0) return 0.0;
    float t = 1.0 - amount;
    return smoothstep(t, t + 0.12, mask);
}

// This body's damage texture at this pixel (all zero when it has none), unpacked to R damage, G dirt, B water, A blood.
// The fluid type can't be filtered (between blood = 2 and none = 0 lies water = 1), so the 2x2 texels a bilinear read
// would blend are gathered, and each fluid's amount is filtered on its own from the texels that hold it.
vec4 bodyDamageAt(vec2 uv) {
    if (v_DamageLayer == 0u) return vec4(0.0);
    vec3 at = vec3(uv, float(v_DamageLayer));
    vec2 rg = texture(u_BodyDamage, at).rg;
    vec4 amount = textureGather(u_BodyDamage, at, 2);
    uvec4 type = uvec4(textureGather(u_BodyDamage, at, 3) * 255.0 + 0.5);
    vec2 f = fract(uv * vec2(textureSize(u_BodyDamage, 0).xy) - 0.5);
    // Gather order: (0,1), (1,1), (1,0), (0,0) of the footprint.
    vec4 w = vec4((1.0 - f.x) * f.y, f.x * f.y, f.x * (1.0 - f.y), (1.0 - f.x) * (1.0 - f.y));
    vec4 a = amount * w;
    float water = dot(a, vec4(equal(type, uvec4(FLUID_WATER))) + vec4(equal(type, uvec4(FLUID_OTHER)))); // any other one looks wet
    float blood = dot(a, vec4(equal(type, uvec4(FLUID_BLOOD))));
    return vec4(rg, water, blood);
}

// Damage texture R is how deep the flesh is hurt, 0..1 over this many metres (BodyDamageSystem.DamageDepthMeters).
const float DAMAGE_DEPTH_M = 0.02;

// The normal pushed in where the damage texture is deep: the surface's height is -R * DAMAGE_DEPTH_M, and its slope
// comes from neighbouring texels, carried into world space by the screen-space derivatives of the position and UV
// (no tangents needed; Mikkelsen's surface gradient).
vec3 dentNormal(vec3 N, vec2 uv) {
    if (v_DamageLayer == 0u) return N; // flat: the same for the whole triangle, so derivatives below stay defined
    vec3 dp1 = dFdx(v_WorldPos), dp2 = dFdy(v_WorldPos);
    vec2 duv1 = dFdx(v_UV), duv2 = dFdy(v_UV);
    float layer = float(v_DamageLayer);
    vec2 texel = 1.0 / vec2(textureSize(u_BodyDamage, 0).xy);
    float hu = (texture(u_BodyDamage, vec3(uv + vec2(texel.x, 0.0), layer)).r - texture(u_BodyDamage, vec3(uv - vec2(texel.x, 0.0), layer)).r) / (2.0 * texel.x);
    float hv = (texture(u_BodyDamage, vec3(uv + vec2(0.0, texel.y), layer)).r - texture(u_BodyDamage, vec3(uv - vec2(0.0, texel.y), layer)).r) / (2.0 * texel.y);
    if (abs(hu) + abs(hv) < 1e-4) return N;

    vec3 r1 = cross(dp2, N), r2 = cross(N, dp1);
    float det = dot(dp1, r1);
    if (abs(det) < 1e-12) return N;
    vec3 gradU = (r1 * duv1.x + r2 * duv2.x) / det; // world gradient of u
    vec3 gradV = (r1 * duv1.y + r2 * duv2.y) / det;
    // Height falls with damage (pushed in). Steep steps (UV seams, a fresh hole's rim) are capped so the lighting holds.
    vec3 surfGrad = -DAMAGE_DEPTH_M * (hu * gradU + hv * gradV);
    float g = length(surfGrad);
    if (g > 2.0) surfGrad *= 2.0 / g;
    return normalize(N - surfGrad);
}

// Micro-relief normal from u_SurfaceDetail.b height map (skin pores, leather pebble, wood grain, metal grooves).
vec3 detailMicroNormal(vec3 N, uint surfaceType, vec2 uv2, float strength) {
    if (strength <= 1e-4) return N;
    vec3 dp1 = dFdx(v_WorldPos), dp2 = dFdy(v_WorldPos);
    vec2 duv1 = dFdx(v_UV2), duv2 = dFdy(v_UV2);
    float layer = float(surfaceType);
    vec2 texel = 1.0 / vec2(textureSize(u_SurfaceDetail, 0).xy);
    float hu = (texture(u_SurfaceDetail, vec3(uv2 + vec2(texel.x, 0.0), layer)).b - texture(u_SurfaceDetail, vec3(uv2 - vec2(texel.x, 0.0), layer)).b) / (2.0 * texel.x);
    float hv = (texture(u_SurfaceDetail, vec3(uv2 + vec2(0.0, texel.y), layer)).b - texture(u_SurfaceDetail, vec3(uv2 - vec2(0.0, texel.y), layer)).b) / (2.0 * texel.y);
    if (abs(hu) + abs(hv) < 1e-4) return N;

    vec3 r1 = cross(dp2, N), r2 = cross(N, dp1);
    float det = dot(dp1, r1);
    if (abs(det) < 1e-12) return N;
    vec3 gradU = (r1 * duv1.x + r2 * duv2.x) / det;
    vec3 gradV = (r1 * duv1.y + r2 * duv2.y) / det;
    vec3 surfGrad = strength * (hu * gradU + hv * gradV);
    float g = length(surfGrad);
    if (g > 0.75) surfGrad *= 0.75 / g;
    return normalize(N - surfGrad);
}

// Water and blood from the body damage texture, over any surface: wet darkens porous surfaces and makes them glossy,
// blood paints a dark wet red that browns as it thins out.
void applyWetAndBlood(inout vec3 base, inout float roughness, inout float metallic, inout float specular, vec4 bd) {
    float wet = clamp(bd.b, 0.0, 1.0);
    if (wet > 0.0) {
        base *= mix(1.0, 0.62, wet * (1.0 - metallic));
        roughness = mix(roughness, 0.08, wet);
        specular = mix(specular, 0.9, wet);
    }
    float blood = smoothstep(0.03, 0.55, bd.a);
    if (blood > 0.0) {
        vec3 bloodColour = mix(vec3(0.30, 0.04, 0.03), vec3(0.20, 0.005, 0.01), smoothstep(0.4, 1.0, bd.a));
        base = mix(base, bloodColour, blood);
        roughness = mix(roughness, 0.22, blood);
        metallic = mix(metallic, 0.0, blood);
        specular = mix(specular, 0.75, blood);
    }
}

SurfaceResult resolveSurface(MaterialSlot m, vec4 bd, vec2 uv0, vec2 uv2) {
    uint type = min(uint(m.params.w + 0.5), SURFACE_COUNT - 1u);
    float dirty = m.params.x;
    float damage = m.params.y;
    float dirt = m.params.z;

    vec4 detail = texture(u_SurfaceDetail, vec3(uv2, float(type)));

    // Three colours, blended through the detail texture's masks; grain modulates brightness around 1.
    vec3 base = mix(mix(m.colorA.rgb, m.colorB.rgb, detail.r), m.colorC.rgb, detail.g);
    float grain = detail.b * 2.0;          // 1.0 = neutral
    float roughVar = detail.a - 0.5;       // -0.5 .. 0.5

    SurfaceResult r;
    r.metallic = 0.0;            // only a hint inside this shader (wet metal doesn't darken); metalness comes from the LUT
    float baseSpecular = m.colorA.a; // the surface's specular from the lighting LUT (SurfaceLighting.yml)
    r.specular = baseSpecular;

    float worn = effectMask(texture(u_EffectMasks, vec3(uv0, 1.0)).r, damage);
    // Hits painted into this body's damage texture (R) cut / scratch / dent exactly where they landed.
    float damageMask = max(worn, smoothstep(0.05, 0.5, bd.r));

    if (type == SURFACE_FLESH) {
        base *= mix(1.0, grain, 0.6);
        r.roughness = 0.55 + roughVar * 0.2;
        // R is depth: a shallow hurt is a bruise (purple, the skin still whole and matte), a deep one splits open into
        // wet red tissue. Bruises add up, so a spot hit again and again goes from purple to red.
        float bruise = smoothstep(0.015, 0.16, bd.r);
        float open = max(worn, smoothstep(0.3, 0.6, bd.r));
        vec3 bruised = mix(base * vec3(0.52, 0.32, 0.56), vec3(0.22, 0.07, 0.25), smoothstep(0.08, 0.3, bd.r));
        base = mix(base, bruised, bruise * 0.85);
        base = mix(base, vec3(0.32, 0.015, 0.02), open);
        r.roughness = mix(r.roughness, 0.2, open);
        r.specular = mix(r.specular, 0.8, open);
    } else if (type == SURFACE_METAL) {
        base *= mix(1.0, grain, 0.8);
        r.metallic = 1.0;
        r.roughness = 0.3 + roughVar * 0.3;
        // Scratches: bright bare metal, a little glossier than the finish around them.
        base = mix(base, min(base * 1.6 + 0.25, vec3(1.0)), damageMask);
        r.roughness = mix(r.roughness, 0.18, damageMask);
    } else if (type == SURFACE_LEATHER) {
        base *= mix(1.0, grain, 0.9);
        r.roughness = 0.7 + roughVar * 0.3;
        // Scuffs: lighter, duller, desaturated.
        vec3 scuff = mix(vec3(luminance(base)), base, 0.5) * 1.45;
        base = mix(base, scuff, damageMask);
        r.roughness = mix(r.roughness, 0.95, damageMask);
    } else if (type == SURFACE_WOOD) {
        base *= mix(1.0, grain, 0.9);
        r.roughness = 0.72 + roughVar * 0.26;
        // Gouges and splinters: raw, pale wood.
        base = mix(base, vec3(0.78, 0.63, 0.44) * mix(1.0, grain, 0.5), damageMask);
        r.roughness = mix(r.roughness, 0.95, damageMask);
    } else if (type == SURFACE_PLASTER) {
        // Hand-troweled adobe / lime stucco: soft chalky mineral matte; damage flakes off to reveal raw clay-straw daub!
        base *= mix(1.0, grain, 0.72);
        r.roughness = 0.88 + roughVar * 0.14;
        r.specular = 0.18;
        vec3 rawAdobe = vec3(0.34, 0.17, 0.08) * mix(0.8, 1.15, detail.b);
        base = mix(base, rawAdobe, damageMask * 0.82);
        r.roughness = mix(r.roughness, 0.97, damageMask);
    } else if (type == SURFACE_STONE) {
        // Quarry masonry, cobbles & fired clay tiles: mineral speckle with chipped lighter rock edges under damage.
        base *= mix(1.0, grain, 0.82);
        r.roughness = 0.68 + roughVar * 0.28;
        vec3 chip = mix(base * 1.25 + 0.06, vec3(0.55, 0.51, 0.45), 0.35);
        base = mix(base, chip, damageMask * 0.65);
        r.roughness = mix(r.roughness, 0.92, damageMask);
    } else if (type == SURFACE_MUD) {
        // Heavily trodden damp village mud: wet puddle tracks become dark & glossy while churned clods stay rough!
        base *= mix(1.0, grain, 0.85);
        float wetPuddle = clamp(1.0 - detail.a * 1.15, 0.0, 1.0);
        base *= mix(1.0, 0.48, wetPuddle);
        r.roughness = clamp(detail.a, 0.12, 0.96);
        r.specular = mix(0.22, 0.88, wetPuddle);
    } else { // SURFACE_PLASTIC
        base *= mix(1.0, grain, 0.2);
        r.roughness = 0.4 + roughVar * 0.1;
        // Stress whitening and chips.
        base = mix(base, mix(base, vec3(0.92), 0.55), damageMask);
        r.roughness = mix(r.roughness, 0.75, damageMask);
    }

    // Dirty: grime over the whole surface, darker and duller. A stretched read of the dirt layer makes it patchy.
    if (dirty > 0.0) {
        float grimePatch = texture(u_EffectMasks, vec3(uv0 * 0.37, 0.0)).r;
        float g = dirty * (0.55 + 0.45 * grimePatch);
        vec3 grimed = mix(vec3(luminance(base)), base, 0.6) * vec3(0.55, 0.5, 0.44);
        base = mix(base, grimed, g);
        r.roughness = mix(r.roughness, 0.9, g * 0.6);
        r.specular *= 1.0 - g * 0.5;
    }

    // Dirt: caked mud wherever the dirt mask passes the amount. Fully covers the surface (no metal shine underneath).
    float mud = texture(u_EffectMasks, vec3(uv0, 0.0)).r;
    float dirtMask = max(effectMask(mud, dirt), smoothstep(0.05, 0.6, bd.g)); // + dirt painted on this body (G)
    vec3 mudColour = vec3(0.24, 0.18, 0.12) * (0.75 + 0.5 * mud);
    base = mix(base, mudColour, dirtMask);
    r.roughness = mix(r.roughness, 0.97, dirtMask);
    r.metallic = mix(r.metallic, 0.0, dirtMask);
    r.specular = mix(r.specular, 0.15, dirtMask);

    applyWetAndBlood(base, r.roughness, r.metallic, r.specular, bd);

    r.albedo = clamp(base, 0.0, 1.0);
    r.roughness = clamp(r.roughness, 0.04, 1.0);
    return r;
}

// How much of a creature's pattern is at a place on the skin (m around the part, m along it). Soft edges as wide as a pixel.
float patternAt(uint pattern, float size, vec2 place) {
    vec2 cell = place / size;
    if (pattern == 3u) {
        cell.x += 0.5 * mod(floor(cell.y), 2.0); // every other row of spots is moved by half
        float off = length(fract(cell) - 0.5);
        float soft = max(fwidth(place.x) + fwidth(place.y), 1e-5) / size;
        return 1.0 - smoothstep(0.3 - soft, 0.3 + soft, off);
    }
    float at = pattern == 1u ? cell.y : cell.x;
    float edge = max((pattern == 1u ? fwidth(place.y) : fwidth(place.x)) / size, 1e-5);
    return 1.0 - smoothstep(0.25 - edge, 0.25 + edge, abs(fract(at) - 0.5));
}

// Gives the material the paint of a creature (PaintCode.cs). Only the colours change, so pores, dirt and blood stay.
void paintSkin(inout MaterialSlot m) {
    uint code = uint(v_TriangleData.y + 0.5);
    float size = 0.01 * pow(50.0, float(code >> 12 & 511u) / 511.0);
    uint pattern = code >> 21 & 3u;
    float amount = patternAt(pattern, size, v_UV2);
    vec3 over = vec3(code >> 8 & 15u, code >> 4 & 15u, code & 15u) / 15.0;
    vec3 paint = pattern == 0u ? v_Color.rgb : mix(v_Color.rgb, over * over, amount * clamp(v_Color.a, 0.0, 1.0));
    float bright = max(luminance(m.colorA.rgb), 0.05);
    m.colorB.rgb = paint * luminance(m.colorB.rgb) / bright;
    m.colorC.rgb = paint * luminance(m.colorC.rgb) / bright;
    m.colorA.rgb = paint;
}

// Lightweight camera-invariant hash & value noise helpers for trim-sheet anti-tiling, per-stone hue breakup, and moss/grime.
float trimHash11(float p) {
    p = fract(p * 0.1031);
    p *= p + 33.33;
    p *= p + p;
    return fract(p);
}

vec2 trimHash22(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.xx + p3.yz) * p3.zy);
}

float trimValueNoise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    float a = trimHash22(i).x;
    float b = trimHash22(i + vec2(1.0, 0.0)).x;
    float c = trimHash22(i + vec2(0.0, 1.0)).x;
    float d = trimHash22(i + vec2(1.0, 1.0)).x;
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

// Per-island Voronoi random ID in continuous UV space (gives every cobble/stone/tile cluster its own hue, value & polish!)
vec2 trimCellJitter(vec2 p) {
    vec2 n = floor(p);
    vec2 f = fract(p);
    float md = 8.0;
    vec2 bestId = vec2(0.0);
    for (int j = -1; j <= 1; j++) {
        for (int i = -1; i <= 1; i++) {
            vec2 g = vec2(float(i), float(j));
            vec2 o = trimHash22(n + g);
            vec2 r = g + o - f;
            float d = dot(r, r);
            if (d < md) {
                md = d;
                bestId = o;
            }
        }
    }
    return bestId;
}

// Fast Rodrigues hue rotation around the (1,1,1) luminance axis (for natural geological stone & clay tile hue variety).
vec3 trimHueShift(vec3 col, float angleRad) {
    const vec3 k = vec3(0.57735027);
    float c = cos(angleRad);
    return col * c + cross(k, col) * sin(angleRad) + k * dot(k, col) * (1.0 - c);
}

// Height-blended 1D stochastic X-strip sampling (Quilez / Heitz-Deliot adapted for X-seamless trim sheets):
// Each 1.0-U tile gets a deterministic U-phase shift & occasional horizontal mirror (never crossing V-strip borders!).
// At the 22% transition zone between adjacent tiles, height-weights prevent ghosting so stones/tiles interlock cleanly!
vec4 sampleTrimNormalHeightStochastic(sampler2D tex, vec2 uv, vec2 uvDx, vec2 uvDy) {
    float tileX = floor(uv.x);
    float fx = fract(uv.x);
    float off0 = trimHash11(tileX * 1.37 + 0.13) * 0.83;
    float flip0 = trimHash11(tileX * 2.19 + 4.71) > 0.5 ? -1.0 : 1.0;
    vec2 uvA = vec2(flip0 * uv.x + off0, uv.y);
    vec4 s0 = textureGrad(tex, uvA, vec2(flip0 * uvDx.x, uvDx.y), vec2(flip0 * uvDy.x, uvDy.y));
    if (flip0 < 0.0) s0.x = 1.0 - s0.x;

    float blend = smoothstep(0.78, 1.0, fx);
    if (blend <= 0.001) return s0;

    float off1 = trimHash11((tileX + 1.0) * 1.37 + 0.13) * 0.83;
    float flip1 = trimHash11((tileX + 1.0) * 2.19 + 4.71) > 0.5 ? -1.0 : 1.0;
    vec2 uvB = vec2(flip1 * uv.x + off1, uv.y);
    vec4 s1 = textureGrad(tex, uvB, vec2(flip1 * uvDx.x, uvDx.y), vec2(flip1 * uvDy.x, uvDy.y));
    if (flip1 < 0.0) s1.x = 1.0 - s1.x;

    // Height-weighted blend (crisp stone-against-stone interlocking, zero ghosting!)
    float h0 = s0.a + (1.0 - blend) * 0.65;
    float h1 = s1.a + blend * 0.65;
    float ma = max(h0, h1) - 0.18;
    float w0 = max(h0 - ma, 0.0);
    float w1 = max(h1 - ma, 0.0);
    float wSum = max(w0 + w1, 1e-4);
    return (s0 * w0 + s1 * w1) / wSum;
}

void main() {
    // Bayer Matrix Dither Alpha Test (Fox Engine LOD/Alpha Transition Style)
    ivec2 screenCoord = ivec2(gl_FragCoord.xy) % 8;
    float bayerValue = texelFetch(u_BayerMatrixMap, screenCoord, 0).r;

    vec3 baseN = normalize(v_Normal);
    float camDist = length(v_WorldPos);
    vec3 V = camDist > 1e-4 ? (-v_WorldPos / camDist) : vec3(0.0, 0.0, 1.0);
    vec3 tint = v_Color.a > 0.001 ? clamp(v_Color.rgb, 0.0, 1.0) : vec3(1.0);

    // Close-range POM on body wounds (u_BodyDamage.r) so cuts & gashes have genuine recessed 3D depth on the human body!
    vec2 uv0 = v_UV;
    float woundPomFade = 1.0 - smoothstep(5.0, 12.0, camDist);
    if (v_DamageLayer != 0u && woundPomFade > 0.01) {
        mat3 tbn0 = pomCotangentFrame(baseN, v_WorldPos, uv0);
        vec3 viewTS0 = normalize(transpose(tbn0) * V);
        float wHit = 0.0;
        uv0 = pomRaymarchWoundR(u_BodyDamage, float(v_DamageLayer), uv0, dFdx(v_UV), dFdy(v_UV), viewTS0, 0.018 * woundPomFade, 8, wHit);
    }

    vec3 N = dentNormal(baseN, uv0);

    if (v_MaterialSlot > 0u) {
        // Surface material path: the vertex shader picked the slot, the slot's type picks how it is shaded.
        MaterialSlot m = materialSlots[v_MaterialSlot - 1u];
        uint type = min(uint(m.params.w + 0.5), SURFACE_COUNT - 1u);
        if (type == SURFACE_GLASS) discard; // what is behind it belongs here
        if (v_TriangleData.y >= 8388608.0) { // bit 23: a painted creature
            paintSkin(m);
            tint = vec3(1.0);
        }

        // Close-range POM + micro-relief normal:
        // If a real trim/normal+height map is bound on set 0 binding 1 (>16 px), run SPOM/POM + tangent normal + crevice AO from it;
        // otherwise fall back to u_SurfaceDetail.b micro-relief (skin pores, leather pebble, wood grain).
        vec2 uv2 = v_UV2;
        float pomCreviceAO = 1.0;
        float trimHeight = 1.0;
        vec3 trimMapN = vec3(0.0, 0.0, 1.0);
        bool hasTrimNormal = textureSize(u_NormalMap, 0).x > 16;
        if (hasTrimNormal) {
            float trimPomFade = 1.0 - smoothstep(14.0, 38.0, camDist);
            mat3 tbnTrim = pomCotangentFrame(N, v_WorldPos, uv0);
            vec2 uv0Dx = dFdx(v_UV);
            vec2 uv0Dy = dFdy(v_UV);
            // Apply deterministic per-tile U phase shift before POM so relief & stochastic normals stay 100% locked!
            float tileX = floor(uv0.x);
            float off0 = trimHash11(tileX * 1.37 + 0.13) * 0.83;
            float flip0 = trimHash11(tileX * 2.19 + 4.71) > 0.5 ? -1.0 : 1.0;
            vec2 pomBaseUV = vec2(flip0 * uv0.x + off0, uv0.y);
            if (trimPomFade > 0.01) {
                vec3 viewTST = normalize(transpose(tbnTrim) * V);
                viewTST.x *= flip0;
                float hitT = 0.0;
                float dPosLen = max(length(fwidth(v_WorldPos)), 1e-4);
                float curv = clamp(length(fwidth(baseN)) / dPosLen * 0.18, 0.0, 0.55);
                vec2 shiftedPomUV = pomBaseUV;
                if (curv > 0.12) {
                    if (!spomCurved2D(u_NormalMap, pomBaseUV, vec2(flip0 * uv0Dx.x, uv0Dx.y), vec2(flip0 * uv0Dy.x, uv0Dy.y), viewTST, 0.044 * trimPomFade, curv, 12, shiftedPomUV, hitT)) {
                        discard;
                    }
                } else {
                    shiftedPomUV = pomRaymarch2D(u_NormalMap, pomBaseUV, vec2(flip0 * uv0Dx.x, uv0Dx.y), vec2(flip0 * uv0Dy.x, uv0Dy.y), viewTST, 0.044 * trimPomFade, 12, hitT);
                }
                vec2 deltaUV = shiftedPomUV - pomBaseUV;
                deltaUV.x *= flip0;
                uv0 += deltaUV;
                uv2 += deltaUV * 4.0;
                pomCreviceAO *= mix(1.0, 0.72, hitT * trimPomFade);
            }
            vec4 nhSample = sampleTrimNormalHeightStochastic(u_NormalMap, uv0, uv0Dx, uv0Dy);
            trimHeight = nhSample.a;
            vec3 mapN = nhSample.rgb * 2.0 - 1.0;
            trimMapN = mapN;
            float mapNLen2 = dot(mapN, mapN);
            if (mapNLen2 > 0.05) {
                vec3 pertN = tbnTrim * (mapN * inversesqrt(mapNLen2));
                if (dot(pertN, pertN) > 1e-6) N = normalize(pertN);
            }
            // Cavity darkening in deep mortar joints, barrel tile troughs, plank seams, and cobble gaps!
            pomCreviceAO *= mix(0.56, 1.0, smoothstep(0.06, 0.52, trimHeight));
        } else {
            float detailPomFade = 1.0 - smoothstep(5.5, 14.0, camDist);
            if (detailPomFade > 0.01) {
                float pomScale = (type == SURFACE_WOOD) ? 0.016
                               : (type == SURFACE_LEATHER) ? 0.014
                               : (type == SURFACE_FLESH) ? 0.008
                               : (type == SURFACE_METAL ? 0.006 : 0.004);
                float normalStr = (type == SURFACE_WOOD) ? 0.0038
                                : (type == SURFACE_LEATHER) ? 0.0034
                                : (type == SURFACE_FLESH) ? 0.0018
                                : 0.0012;
                mat3 tbn2 = pomCotangentFrame(N, v_WorldPos, uv2);
                vec3 viewTS2 = normalize(transpose(tbn2) * V);
                float hitD = 0.0;
                uv2 = pomRaymarchDetailB(u_SurfaceDetail, float(type), uv2, dFdx(v_UV2), dFdy(v_UV2), viewTS2, pomScale * detailPomFade, 8, hitD);
                N = detailMicroNormal(N, type, uv2, normalStr * detailPomFade);
                pomCreviceAO = mix(1.0, 0.88, hitD * detailPomFade);
            }
        }

        vec4 bd = bodyDamageAt(uv0);
        SurfaceResult s = resolveSurface(m, bd, uv0, uv2);

        // Non-repeating anti-tiling breakup for trim-sheeted architecture & roads (Insomniac macro variation + per-stone hue/moss + road-edge dirt wear!):
        if (hasTrimNormal && type != SURFACE_METAL) {
            // Irrational-frequency continuous UV coordinates never repeat on integer 1.0 tile boundaries!
            float macroA = trimValueNoise(uv0 * vec2(0.31, 0.73));
            float macroB = trimValueNoise(uv0 * vec2(0.89, 2.17) + vec2(17.3, 9.1));
            float macroPatch = macroA * 0.65 + macroB * 0.35;

            if (type == SURFACE_PLASTER) {
                // Adobe / lime-stucco walls: soft painterly limewash mottling + warm ochre/terracotta plaster shifts (no polygonal cells!)
                float wash = trimValueNoise(uv0 * vec2(1.45, 3.10) + vec2(5.2, 2.7));
                float hueAngle = (macroA - 0.5) * 0.14 + (wash - 0.5) * 0.08;
                float valVar   = mix(0.82, 1.16, macroPatch) * mix(0.92, 1.08, wash);
                s.albedo = clamp(trimHueShift(s.albedo, hueAngle) * valVar, 0.0, 1.0);
                // Subtle weathered water stains & adobe earthiness in trowel hollows
                float hollow = smoothstep(0.42, 0.14, trimHeight);
                s.albedo = mix(s.albedo, s.albedo * vec3(0.78, 0.68, 0.56), hollow * 0.35);
            } else if (type == SURFACE_WOOD) {
                // Gnarled alternating timber & oak planks: per-plank tone/warmth shift so planks never look uniform
                vec2 plankCell = trimCellJitter(uv0 * vec2(2.4, 16.0));
                float hueAngle = (plankCell.x - 0.5) * 0.16 + (macroA - 0.5) * 0.10;
                float valVar   = mix(0.76, 1.20, plankCell.y) * mix(0.88, 1.12, macroPatch);
                s.albedo = clamp(trimHueShift(s.albedo, hueAngle) * valVar, 0.0, 1.0);
            } else if (type == SURFACE_MUD) {
                // Trodden muddy alleyways: patchy wet mud puddles vs trampled earth tracks
                float puddle = smoothstep(0.48, 0.76, macroB * 0.6 + (1.0 - trimHeight) * 0.4);
                s.albedo *= mix(0.88, 0.52, puddle) * mix(0.86, 1.14, macroA);
                s.roughness = mix(s.roughness, 0.14, puddle * 0.75);
                s.specular  = mix(s.specular, 0.85, puddle * 0.75);
            } else {
                // Dense Bogenmuster cobbles, fractured fieldstone, flagstones & clay roof tiles (Photos 1-4!):
                // Crisp per-stone basalt/granite/rust-ochre color variation + worn-top polish + mossy gravel crevices!
                vec2 cellRand = trimCellJitter(uv0 * vec2(26.0, 68.0));
                float reliefMask = smoothstep(0.04, 0.24, length(trimMapN.xy) + smoothstep(0.45, 0.15, trimHeight) * 0.5);
                // Mix individual stones across cool blue-grey basalt, silver granite, and warm iron-oxide ochre!
                vec3 stoneTint = mix(vec3(0.84, 0.90, 1.04), vec3(1.18, 0.98, 0.76), cellRand.x);
                float stoneVal = mix(0.62, 1.32, cellRand.y);
                float hueAngle = (cellRand.x - 0.5) * 0.28 * reliefMask + (macroA - 0.5) * 0.16;
                s.albedo = clamp(trimHueShift(s.albedo * mix(vec3(1.0), stoneTint, reliefMask * 0.75), hueAngle)
                                 * mix(1.0, stoneVal, reliefMask * 0.85) * mix(0.80, 1.18, macroPatch), 0.0, 1.0);

                // Worn stone/tile tops get slightly smoother/glossier while fractured rough stones stay matte
                s.roughness = clamp(s.roughness + (cellRand.x - 0.5) * 0.28 * reliefMask - smoothstep(0.62, 0.92, trimHeight) * 0.18, 0.20, 0.98);
            }

            // Deep crevices (cobble grout, stone mortar, roof tile troughs, plank joints) collect dark earthy dirt & patchy olive moss!
            float crevice = smoothstep(0.40, 0.10, trimHeight);
            if (crevice > 0.01 && type != SURFACE_PLASTER) {
                float mossPatch = smoothstep(0.54, 0.76, macroA * 0.7 + macroB * 0.3);
                vec3 groutCol = mix(vec3(0.065, 0.052, 0.036), vec3(0.062, 0.118, 0.030), mossPatch * 0.80);
                s.albedo = mix(s.albedo, groutCol, crevice * 0.80);
                s.roughness = mix(s.roughness, 0.96, crevice * 0.85);
            }

            // Road-edge organic dirt/mud encroachment (encoded in v_Color.a < 0.98 by SettlementMeshBuilder):
            // Feathers cobbles and worn village lanes unevenly into packed earth & mud below so edges never look robot-laid!
            if (v_Color.a < 0.98) {
                float edgeFactor = clamp(1.0 - v_Color.a, 0.0, 1.0);
                float dirtBreak = smoothstep(0.22, 0.78, edgeFactor * 1.15 + (macroB - 0.45) * 0.70 - trimHeight * 0.48);
                vec3 vergeEarth = mix(vec3(0.14, 0.095, 0.048), vec3(0.095, 0.12, 0.042), smoothstep(0.55, 0.82, macroA));
                s.albedo = mix(s.albedo, vergeEarth, dirtBreak * 0.92);
                s.roughness = mix(s.roughness, 0.95, dirtBreak * 0.88);
                tint = vec3(1.0); // don't also multiply vertex color as flat tint when using alpha as dirt mask!
            }
        }

        out_RT0 = vec4(s.albedo * tint * pomCreviceAO, GlowCode(max(v_Glow, m.extra.x)));
        out_RT1 = vec4(N * 0.5 + 0.5, clamp(m.colorC.a, 0.0, 1.0)); // view-dependent roughness of the surface
        // B: surface type + 1 (0 stays "no surface material" so the lighting pass leaves those pixels as before).
        // SSS translucency of the surface; blood and mud on top stop light from scattering through.
        float translucency = clamp(m.colorB.a, 0.0, 1.0) * (1.0 - smoothstep(0.05, 0.6, max(bd.a, bd.g)));
        out_RT2 = vec4(s.roughness, clamp(s.specular, 0.0, 1.0), float(type + 1u) / 255.0, translucency);
        return;
    }

    // Legacy / trim-sheet textured path: tangent-space normal mapping (u_NormalMap.rgb) + SPOM/POM height displacement (u_NormalMap.a)!
    float legacyPomFade = 1.0 - smoothstep(14.0, 38.0, camDist);
    float legacyAO = 1.0;
    mat3 tbnL = pomCotangentFrame(N, v_WorldPos, uv0);
    if (legacyPomFade > 0.01) {
        vec3 viewTSL = normalize(transpose(tbnL) * V);
        float hitL = 0.0;
        // Estimate local convex curvature from screen-space normal vs position derivatives for curved SPOM on turrets/arches/columns
        float dPosLen = max(length(fwidth(v_WorldPos)), 1e-4);
        float curv = clamp(length(fwidth(baseN)) / dPosLen * 0.18, 0.0, 0.55);
        if (curv > 0.12) {
            vec2 spomUV;
            if (!spomCurved2D(u_NormalMap, uv0, dFdx(v_UV), dFdy(v_UV), viewTSL, 0.042 * legacyPomFade, curv, 12, spomUV, hitL)) {
                discard;
            }
            uv0 = spomUV;
        } else {
            uv0 = pomRaymarch2D(u_NormalMap, uv0, dFdx(v_UV), dFdy(v_UV), viewTSL, 0.042 * legacyPomFade, 12, hitL);
        }
        legacyAO = mix(1.0, 0.68, hitL * legacyPomFade);
    }
    vec3 mapN = texture(u_NormalMap, uv0).rgb * 2.0 - 1.0;
    float mapNLen2 = dot(mapN, mapN);
    if (mapNLen2 > 0.05) {
        mapN *= inversesqrt(mapNLen2);
        // Flat default normal (0, 0, 1) keeps N unchanged; trim-sheet bevels/bricks/cobbles perturb N in world space!
        vec3 pertN = tbnL * mapN;
        if (dot(pertN, pertN) > 1e-6) N = normalize(pertN);
    }

    vec4 albedoSample = texture(u_AlbedoMap, uv0);
    if (albedoSample.a - u_Material.alphaCutoff < bayerValue) {
        discard;
    }

    // A damage texture on a mesh without surface materials still shows its dirt, water and blood on the albedo.
    vec3 albedo = albedoSample.rgb * tint * legacyAO;
    if (v_DamageLayer != 0u) {
        vec4 bd = bodyDamageAt(uv0);
        float legacyRoughness = u_Material.roughness, legacyMetallic = 0.0, legacySpecular = 1.0;
        albedo = mix(albedo, vec3(0.24, 0.18, 0.12), smoothstep(0.05, 0.6, bd.g));
        applyWetAndBlood(albedo, legacyRoughness, legacyMetallic, legacySpecular, bd);
    }

    out_RT0 = vec4(albedo, GlowCode(v_Glow)); // RT0
    out_RT1 = vec4(N * 0.5 + 0.5, 0.0);     // RT1: no view-dependent roughness
    out_RT2 = vec4(u_Material.roughness, 0.5, float(u_Material.materialID) / 255.0, 0.0); // RT2: specular 0.5, no SSS
}
