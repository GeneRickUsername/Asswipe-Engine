#ifdef GBUFFER_OPAQUE
// Pure opaque G-buffer path (houses, roofs, cobbles, props, characters): zero discard -> 100% hardware Early-Z!
layout(early_fragment_tests) in;
#endif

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
const uint SURFACE_CLOTH   = 9u; // woven threads
const uint SURFACE_MAIL    = 10u; // rings of iron
const uint SURFACE_COUNT   = 11u;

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

SurfaceResult resolveSurface(MaterialSlot m, vec4 bd, vec2 uv0, vec2 uv2, vec2 effectUV) {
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

    float worn = effectMask(texture(u_EffectMasks, vec3(effectUV, 1.0)).r, damage);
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
    } else if (type == SURFACE_CLOTH) {
        base *= mix(1.0, grain, 0.8);
        r.roughness = 0.88 + roughVar * 0.16;
        // Threadbare: paler, and it doesn't shine.
        base = mix(base, mix(vec3(luminance(base)), base, 0.6) * 1.35 + 0.02, damageMask * 0.8);
        r.roughness = mix(r.roughness, 0.98, damageMask);
    } else if (type == SURFACE_MAIL) {
        base *= mix(1.0, grain, 0.95);
        r.metallic = 1.0;
        r.roughness = clamp(0.42 + roughVar * 0.6, 0.15, 0.95);
        // Broken rings leave holes.
        base = mix(base, m.colorB.rgb * 0.5, damageMask * 0.85);
        r.roughness = mix(r.roughness, 0.95, damageMask);
    } else { // SURFACE_PLASTIC
        base *= mix(1.0, grain, 0.2);
        r.roughness = 0.4 + roughVar * 0.1;
        // Stress whitening and chips.
        base = mix(base, mix(base, vec3(0.92), 0.55), damageMask);
        r.roughness = mix(r.roughness, 0.75, damageMask);
    }

    // Dirty: grime over the whole surface, darker and duller. A stretched read of the dirt layer makes it patchy.
    if (dirty > 0.0) {
        float grimePatch = texture(u_EffectMasks, vec3(effectUV * 0.37, 0.0)).r;
        float g = dirty * (0.55 + 0.45 * grimePatch);
        vec3 grimed = mix(vec3(luminance(base)), base, 0.6) * vec3(0.55, 0.5, 0.44);
        base = mix(base, grimed, g);
        r.roughness = mix(r.roughness, 0.9, g * 0.6);
        r.specular *= 1.0 - g * 0.5;
    }

    // Dirt: caked mud wherever the dirt mask passes the amount. Fully covers the surface (no metal shine underneath).
    float mud = texture(u_EffectMasks, vec3(effectUV, 0.0)).r;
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

// True 2D quintic gradient Perlin noise (zero directional grid streaks) + 3-octave FBM & sharp Height-Blend!
float trimPerlin2D(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec2 g00 = normalize(trimHash22(i + vec2(0.0, 0.0)) * 2.0 - 1.0 + vec2(1e-4));
    vec2 g10 = normalize(trimHash22(i + vec2(1.0, 0.0)) * 2.0 - 1.0 + vec2(1e-4));
    vec2 g01 = normalize(trimHash22(i + vec2(0.0, 1.0)) * 2.0 - 1.0 + vec2(1e-4));
    vec2 g11 = normalize(trimHash22(i + vec2(1.0, 1.0)) * 2.0 - 1.0 + vec2(1e-4));
    float n00 = dot(g00, f - vec2(0.0, 0.0));
    float n10 = dot(g10, f - vec2(1.0, 0.0));
    float n01 = dot(g01, f - vec2(0.0, 1.0));
    float n11 = dot(g11, f - vec2(1.0, 1.0));
    return mix(mix(n00, n10, u.x), mix(n01, n11, u.x), u.y);
}

float trimPerlinFbm2(vec2 p) {
    float s = trimPerlin2D(p) * 0.65 + trimPerlin2D(p * 2.03 + vec2(17.1, 31.7)) * 0.35;
    return clamp(s * 0.90 + 0.5, 0.0, 1.0);
}

// Sharp height-blend weight of layer A over layer B (0 = B, 1 = A; rocks/plaster poke cleanly through soil/moss!)
float trimHeightBlend(float hA, float hB, float depth) {
    float ma = max(hA, hB) - depth;
    float wA = max(hA - ma, 0.0);
    float wB = max(hB - ma, 0.0);
    return wA / max(wA + wB, 1e-4);
}

// Fast branchless warm/cool geological hue shift (0 trig ops vs cos/sin Rodrigues rotation!)
vec3 trimHueShift(vec3 col, float angleRad) {
    return col * (1.0 + vec3(angleRad * 0.9, angleRad * 0.15, -angleRad * 0.9));
}

// Height-blended 1D stochastic X-strip sampling for BOTH Normal+Height (u_NormalMap) AND pixel-exact Material Mask (u_AlbedoMap):
// Uses pre-POM tileX/fx so POM UV displacement never snaps a pixel across an integer tile seam into a different random tile!
void sampleTrimPairStochastic(
    sampler2D nhTex, sampler2D maskTex, bool readMask,
    vec2 uv, vec2 uvDx, vec2 uvDy, float camDist, float tileX, float fx,
    out vec4 nhOut, out vec4 maskOut, out float winTileX)
{
    float off0 = trimHash11(tileX * 1.37 + 0.13) * 0.83;
    float flip0 = trimHash11(tileX * 2.19 + 4.71) > 0.5 ? -1.0 : 1.0;
    vec2 uvA = vec2(flip0 * uv.x + off0, uv.y);
    vec2 dxA = vec2(flip0 * uvDx.x, uvDx.y);
    vec2 dyA = vec2(flip0 * uvDy.x, uvDy.y);
    vec4 s0 = textureGrad(nhTex, uvA, dxA, dyA);
    if (flip0 < 0.0) s0.x = 1.0 - s0.x;
    vec4 m0 = readMask ? textureGrad(maskTex, uvA, dxA, dyA) : vec4(0.5, 0.0, 1.0, 0.5);

    float blend = smoothstep(0.80, 1.0, fx);
    if (blend <= 0.001 || camDist > 24.0) {
        nhOut = s0;
        maskOut = m0;
        winTileX = tileX;
        return;
    }

    float off1 = trimHash11((tileX + 1.0) * 1.37 + 0.13) * 0.83;
    float flip1 = trimHash11((tileX + 1.0) * 2.19 + 4.71) > 0.5 ? -1.0 : 1.0;
    vec2 uvB = vec2(flip1 * uv.x + off1, uv.y);
    vec2 dxB = vec2(flip1 * uvDx.x, uvDx.y);
    vec2 dyB = vec2(flip1 * uvDy.x, uvDy.y);
    vec4 s1 = textureGrad(nhTex, uvB, dxB, dyB);
    if (flip1 < 0.0) s1.x = 1.0 - s1.x;
    vec4 m1 = readMask ? textureGrad(maskTex, uvB, dxB, dyB) : vec4(0.5, 0.0, 1.0, 0.5);

    // Height-weighted blend (crisp stone-against-stone interlocking, zero ghosting!)
    float h0 = s0.a + (1.0 - blend) * 0.65;
    float h1 = s1.a + blend * 0.65;
    float ma = max(h0, h1) - 0.14;
    float w0 = max(h0 - ma, 0.0);
    float w1 = max(h1 - ma, 0.0);
    float wSum = max(w0 + w1, 1e-4);
    nhOut = (s0 * w0 + s1 * w1) / wSum;
    maskOut = (m0 * w0 + m1 * w1) / wSum;
    // Never blur discrete stone/tile/plank ID across tile transitions!
    maskOut.r = w0 >= w1 ? m0.r : m1.r;
    winTileX = w0 >= w1 ? tileX : (tileX + 1.0);
}

void main() {
#ifndef GBUFFER_OPAQUE
    // Bayer Matrix Dither Alpha Test (only needed on cutout/dithered meshes, skipped on opaque path!)
    ivec2 screenCoord = ivec2(gl_FragCoord.xy) % 8;
    float bayerValue = texelFetch(u_BayerMatrixMap, screenCoord, 0).r;
#endif

    vec3 baseN = normalize(v_Normal);
    float camDist = length(v_WorldPos);
    vec3 V = camDist > 1e-4 ? (-v_WorldPos / camDist) : vec3(0.0, 0.0, 1.0);
    vec3 tint = v_Color.a > 0.001 ? clamp(v_Color.rgb, 0.0, 1.0) : vec3(1.0);

    // Compute screen-space derivatives in uniform control flow (required by GLSL/SPIR-V & Mesa lavapipe)
    vec2 uv0Dx = dFdx(v_UV);
    vec2 uv0Dy = dFdy(v_UV);
    vec2 uv2Dx = dFdx(v_UV2);
    vec2 uv2Dy = dFdy(v_UV2);
    float dPosLen = max(length(fwidth(v_WorldPos)), 1e-4);
    float baseNCurv = length(fwidth(baseN)) / dPosLen;

    // Close-range POM on body wounds (u_BodyDamage.r) so cuts & gashes have genuine recessed 3D depth on the human body!
    vec2 uv0 = v_UV;
    float woundPomFade = 1.0 - smoothstep(5.0, 12.0, camDist);
    if (v_DamageLayer != 0u && woundPomFade > 0.01) {
        mat3 tbn0 = pomCotangentFrame(baseN, v_WorldPos, uv0);
        vec3 viewTS0 = normalize(transpose(tbn0) * V);
        float wHit = 0.0;
        uv0 = pomRaymarchWoundR(u_BodyDamage, float(v_DamageLayer), uv0, uv0Dx, uv0Dy, viewTS0, 0.018 * woundPomFade, 8, wHit);
    }

    vec3 N = dentNormal(baseN, uv0);

    if (v_MaterialSlot > 0u) {
        // Surface material path: the vertex shader picked the slot, the slot's type picks how it is shaded.
        MaterialSlot m = materialSlots[v_MaterialSlot - 1u];
        uint type = min(uint(m.params.w + 0.5), SURFACE_COUNT - 1u);
#ifndef GBUFFER_OPAQUE
        if (type == SURFACE_GLASS) discard; // what is behind it belongs here
#endif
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
        vec4 trimMask = vec4(0.5, 0.0, 1.0, 0.5);
        float trimWinTileX = 0.0;
        bool hasTrimNormal = textureSize(u_NormalMap, 0).x > 16;
        bool hasTrimMask = hasTrimNormal && textureSize(u_AlbedoMap, 0).x > 16;
        if (hasTrimNormal) {
            // Crisp SPOM/POM on close/mid streets (4..10 m plaster, 14..32 m stone/wood/mud);
            // beyond 32 m the 2K trim normal map + cavity AO carries full detail at 0 POM cost!
            float trimPomFade = 1.0 - smoothstep(14.0, 32.0, camDist);
            if (type == SURFACE_PLASTER) trimPomFade *= 1.0 - smoothstep(4.0, 10.0, camDist);
            vec2 uvPerMeter;
            mat3 tbnTrim = pomCotangentFrameAniso(N, v_WorldPos, uv0, uvPerMeter);
            // Determine exact V-strip bounds around the active trim band so deep 24-step 3D POM never bleeds across strips!
            float vq = clamp(uv0.y, 0.0, 0.999);
            float sUV = v_TriangleData.x;
            vec2 vBounds = vec2(0.002, 0.998);
            if (vq < 0.25) {
                if (type == SURFACE_PLASTER) vBounds = vec2(0.191, 0.434);
                else if (vq < 0.125 && sUV > 0.25) vBounds = vec2(0.003, 0.122);
                else if (vq < 0.1875 && type == SURFACE_WOOD) vBounds = vec2(0.128, 0.184);
                else vBounds = vec2(0.005, 0.245);
            } else if (vq < 0.50) {
                vBounds = (type == SURFACE_PLASTER) ? vec2(0.191, 0.434) : vec2(0.255, 0.495);
            } else if (vq < 0.75) {
                vBounds = (type == SURFACE_MUD)
                    ? (vq < 0.625 ? vec2(0.504, 0.621) : vec2(0.629, 0.746))
                    : (vq < 0.5625 ? vec2(0.441, 0.559) : (vq < 0.6875 ? vec2(0.566, 0.684) : vec2(0.691, 0.747)));
            } else if (sUV > 0.78) {
                vBounds = vec2(0.880, 0.995);
            } else if (type == SURFACE_METAL) {
                vBounds = vec2(0.941, 0.997);
            } else if (vq < 0.875 && uvPerMeter.y > 0.15) {
                vBounds = vec2(0.755, 0.870);
            } else {
                vBounds = vec2(0.754, 0.934);
            }

            // Lock pre-POM stochastic tile identity so POM displacement never crosses an integer seam into another random tile!
            float tileX = floor(uv0.x);
            float tileFx = fract(uv0.x);
            float off0 = trimHash11(tileX * 1.37 + 0.13) * 0.83;
            float flip0 = trimHash11(tileX * 2.19 + 4.71) > 0.5 ? -1.0 : 1.0;
            // Smoothly relax POM depth right across the narrow 20% tile cross-fade so tileX -> tileX+1 never shears!
            float seamRelax = 1.0 - smoothstep(0.80, 0.96, tileFx) * (1.0 - smoothstep(0.96, 1.0, tileFx));
            vec2 pomBaseUV = vec2(flip0 * uv0.x + off0, uv0.y);
            if (trimPomFade > 0.01) {
                vec3 viewTST = normalize(transpose(tbnTrim) * V);
                viewTST.x *= flip0;
                float hitT = 0.0;
                float curv = clamp(baseNCurv * 0.22, 0.0, 0.60);
                // Realistic continuous relief depth (6.5 cm cobbles/fieldstones, 8 cm wet mud ruts, 3.8 cm wood, 2.2 cm plaster)
                // keeps lateral parallax steps smaller than individual stones so secant-interpolated SPOM stays silky smooth!
                float depthMeters = (type == SURFACE_PLASTER) ? 0.022
                                  : (type == SURFACE_STONE)   ? 0.065
                                  : (type == SURFACE_MUD)     ? (vq >= 0.625 ? 0.080 : 0.048)
                                                              : 0.038;
                vec2 uvDepth = (depthMeters * trimPomFade * seamRelax) * uvPerMeter;
                float stepTier = 1.0 - smoothstep(6.0, 28.0, camDist);
                int pomSteps = int(mix(3.0, 5.0, stepTier));
                vec2 shiftedPomUV = pomBaseUV;
                if (curv > 0.10) {
                    // Shade deepest curved parallax step instead of discarding so opaque geometry stays early-Z clean!
                    spomCurvedTrim2D(u_NormalMap, pomBaseUV, vec2(flip0 * uv0Dx.x, uv0Dx.y), vec2(flip0 * uv0Dy.x, uv0Dy.y), viewTST, uvDepth, vBounds, curv, pomSteps, shiftedPomUV, hitT);
                } else {
                    shiftedPomUV = pomRaymarchTrim2D(u_NormalMap, pomBaseUV, vec2(flip0 * uv0Dx.x, uv0Dx.y), vec2(flip0 * uv0Dy.x, uv0Dy.y), viewTST, uvDepth, vBounds, pomSteps, hitT);
                }
                vec2 deltaUV = shiftedPomUV - pomBaseUV;
                deltaUV.x *= flip0;
                uv0 += deltaUV;
                uv2 += (deltaUV / max(uvPerMeter, vec2(0.02))) * 0.38;
                // Smooth self-occlusion darkening along parallax cavities
                pomCreviceAO *= mix(1.0, (type == SURFACE_PLASTER ? 0.86 : 0.60), hitT * trimPomFade);
            }
            vec4 nhSample;
            sampleTrimPairStochastic(u_NormalMap, u_AlbedoMap, hasTrimMask, uv0, uv0Dx, uv0Dy, camDist, tileX, tileFx, nhSample, trimMask, trimWinTileX);
            trimHeight = nhSample.a;
            vec3 mapN = nhSample.rgb * 2.0 - 1.0;
            float mapNLen2 = dot(mapN, mapN);
            if (mapNLen2 > 0.05) {
                vec3 pertN = tbnTrim * (mapN * inversesqrt(mapNLen2));
                if (dot(pertN, pertN) > 1e-6) N = normalize(pertN);
            }
            // 2K trim sheet normal map already carries crisp architectural/stone micro-relief (skip 4 redundant detailMicroNormal taps!)
            // Deep pitch-dark shadowed joints for cobbles/masonry/tiles vs gentle plaster trowel hollows!
            float minCavityAO = (type == SURFACE_PLASTER) ? 0.74 : (type == SURFACE_STONE ? 0.12 : 0.42);
            pomCreviceAO *= mix(minCavityAO, 1.0, smoothstep(0.05, 0.42, trimHeight));
        } else {
            float detailPomFade = 1.0 - smoothstep(12.0, 32.0, camDist);
            if (detailPomFade > 0.01) {
                float pomScale = (type == SURFACE_WOOD) ? 0.016
                               : (type == SURFACE_LEATHER) ? 0.014
                               : (type == SURFACE_FLESH || type == SURFACE_MAIL) ? 0.008
                               : (type == SURFACE_METAL ? 0.006 : 0.004);
                float normalStr = (type == SURFACE_WOOD) ? 0.0038
                                : (type == SURFACE_LEATHER) ? 0.0034
                                : (type == SURFACE_MAIL) ? 0.0034
                                : (type == SURFACE_FLESH) ? 0.0018
                                : 0.0012;
                mat3 tbn2 = pomCotangentFrame(N, v_WorldPos, uv2);
                vec3 viewTS2 = normalize(transpose(tbn2) * V);
                float hitD = 0.0;
                uv2 = pomRaymarchDetailB(u_SurfaceDetail, float(type), uv2, uv2Dx, uv2Dy, viewTS2, pomScale * detailPomFade, 8, hitD);
                N = detailMicroNormal(N, type, uv2, normalStr * detailPomFade);
                pomCreviceAO = mix(1.0, 0.88, hitD * detailPomFade);
            }
        }

        vec4 bd = bodyDamageAt(uv0);
        // Fast-path: trim-sheeted architecture & roads (Plaster/Wood/Mud/Stone) compute their full albedo/roughness/specular
        // from trimMask + procedural noise below; skip the 4 wasted u_SurfaceDetail/u_EffectMasks fetches in resolveSurface()
        // when no body damage, grime, dirt, or wear params are active!
        bool skipResolve = hasTrimNormal && type != SURFACE_METAL && v_DamageLayer == 0u
            && m.params.x <= 0.0 && m.params.y <= 0.0 && m.params.z <= 0.0;
        SurfaceResult s;
        if (skipResolve) {
            s.albedo = m.colorA.rgb;
            s.roughness = 0.8;
            s.metallic = 0.0;
            s.specular = m.colorA.a;
        } else {
            vec2 effectUV = hasTrimNormal ? (uv2 * 0.45) : uv0;
            s = resolveSurface(m, bd, uv0, uv2, effectUV);
        }

        // Pixel-exact Material-Mask + Isotropic 2D Perlin Noise + Sharp Height-Blend for trim-sheeted architecture & roads!
        if (hasTrimNormal && type != SURFACE_METAL) {
            float stoneId   = trimMask.r; // 100% locked to exact stone / tile / plank borders!
            float edgeChip  = trimMask.g; // curvature-based chiseled edge wear highlight
            float solidMask = trimMask.b; // 1 = solid rock/plank/plaster top-coat, 0 = deep mortar/seam/raw daub
            float microRgh  = trimMask.a;

            // Fast camera-invariant isotropic value-noise breakup on world-meter uv2 (2 noise evals instead of 3!)
            float macroPerlin = trimValueNoise(uv2 * 0.52);
            float finePerlin  = trimValueNoise(uv2 * 3.80 + vec2(23.7, 19.1));
            float midPerlin   = macroPerlin * 0.65 + finePerlin * 0.35;
            // Per-island deterministic geological seed across stochastic tiles (never splits a single stone!)
            float rockSeed = fract(stoneId + trimHash11(trimWinTileX * 3.17 + 0.53) * 0.73);

            if (type == SURFACE_PLASTER) {
                // Authentic chalky Old-World lime-plaster / adobe (Kalkputz) — Perlin wash + height-blended raw clay daub!
                float limeWash = clamp(macroPerlin * 0.55 + midPerlin * 0.30 + (stoneId - 0.5) * 0.35, 0.0, 1.0);
                vec3 stuccoCol = mix(m.colorA.rgb, m.colorB.rgb, limeWash);
                // Mineral sand-plaster grain from fine isotropic Perlin (zero vertical wood streaks!)
                stuccoCol *= mix(0.90, 1.08, finePerlin) * mix(0.92, 1.06, macroPerlin);
                // Subtle warm mineral hue drift across aged limewash
                stuccoCol = clamp(trimHueShift(stuccoCol, (macroPerlin - 0.5) * 0.07), 0.0, 1.0);

                // Perlin height-blend weathered raw clay-adobe daub (colorC) inside recessed plaster chips & damp skirts!
                float adobeH  = (1.0 - solidMask) * 0.85 + midPerlin * 0.28;
                float stuccoH = trimHeight * 0.85 + 0.16;
                float adobeW  = trimHeightBlend(adobeH, stuccoH, 0.10);
                vec3 rawAdobe = m.colorC.rgb * mix(0.80, 1.16, finePerlin);
                s.albedo = mix(stuccoCol, rawAdobe, adobeW * 0.82);
                s.roughness = mix(0.89 + (microRgh - 0.5) * 0.10, 0.97, adobeW);
                s.specular  = mix(0.16, 0.10, adobeW);
            } else if (type == SURFACE_WOOD) {
                // Alternating gnarled oak planks & structural timber: pixel-exact per-plank tone from stoneId!
                vec3 plankCol = rockSeed < 0.5
                    ? mix(m.colorA.rgb, m.colorB.rgb, rockSeed * 2.0)
                    : mix(m.colorB.rgb, m.colorC.rgb, (rockSeed - 0.5) * 2.0);
                plankCol *= mix(0.82, 1.16, finePerlin) * mix(0.88, 1.12, macroPerlin);
                plankCol = clamp(trimHueShift(plankCol, (rockSeed - 0.5) * 0.10), 0.0, 1.0);
                // Darken recessed plank seams & drying splits cleanly
                s.albedo = mix(plankCol * 0.34, plankCol, smoothstep(0.08, 0.55, solidMask));
                s.roughness = clamp(0.70 + (microRgh - 0.5) * 0.24 + (1.0 - solidMask) * 0.25, 0.35, 0.97);
            } else if (type == SURFACE_MUD) {
                // Flush dirt roads (v = 0.504..0.621, Photos 1 & 2) & deeply churned wet mud + standing puddles (v = 0.629..0.746, Photos 3 & 4)!
                // Organic Perlin + height-driven Bayer alpha dither dissolves the flush outer edge seamlessly into grass & terrain!
#ifndef GBUFFER_OPAQUE
                if (v_Color.a < 0.88) {
                    float edgeT = clamp(v_Color.a / 0.88, 0.0, 1.0);
                    float mudEdge = clamp(edgeT * 1.18 + (midPerlin - 0.5) * 0.95 + (finePerlin - 0.5) * 0.45 + (trimHeight - 0.48) * 0.35 - 0.14, 0.0, 1.0);
                    if (mudEdge < bayerValue) discard;
                }
#endif

                bool isWetMudTrack = v_UV.y >= 0.625;
                if (!isWetMudTrack) {
                    // DRY PACKED COUNTRY DIRT & GRAVEL FOOTPATH (Photos 1 & 2):
                    // stoneId = compacted track tone, edgeChip = embedded gravel pebble mask, solidMask = dry vs shallow rut
                    float trackMix = clamp(stoneId * 0.72 + midPerlin * 0.28, 0.0, 1.0);
                    vec3 dirtCol = mix(m.colorB.rgb, m.colorA.rgb, trackMix);
                    dirtCol *= mix(0.82, 1.18, finePerlin) * mix(0.88, 1.12, macroPerlin);
                    // Embedded pale crushed gravel pebbles & scattered stones (Photo 2!)
                    float pebMask = smoothstep(0.18, 0.65, trimMask.g);
                    vec3 pebCol = m.colorC.rgb * mix(0.75, 1.25, finePerlin);
                    dirtCol = mix(dirtCol, pebCol, pebMask * 0.82);
                    // Slight darkening in deeper footprints/ruts & organic grass-verge soil tint near edges
                    dirtCol *= mix(0.72, 1.0, smoothstep(0.25, 0.85, solidMask));
                    s.albedo = clamp(dirtCol, 0.0, 1.0);
                    s.roughness = clamp(0.92 + (microRgh - 0.5) * 0.10 - pebMask * 0.12, 0.72, 0.98);
                    s.specular  = mix(0.16, 0.28, pebMask);
                } else {
                    // CHURNED WET MUD TRACK WITH BOOTPRINTS, SQUEEZED RIDGES & STANDING WATER PUDDLES (Photos 3 & 4!):
                    // solidMask: 0.0 = mirror standing water puddle, 0.25..0.68 = glistening wet squished mud, 0.72..1.0 = drier clod crests!
                    float puddlePool = smoothstep(0.18, 0.02, solidMask) * smoothstep(0.18, 0.48, macroPerlin + 0.16);
                    float wetFilm    = smoothstep(0.76, 0.16, solidMask);

                    vec3 dryClod = mix(m.colorB.rgb, m.colorA.rgb, clamp(stoneId * 0.65 + midPerlin * 0.35, 0.0, 1.0));
                    dryClod *= mix(0.76, 1.24, finePerlin) * mix(0.86, 1.14, macroPerlin);
                    // Subtle pale dusty ridge catch on highest squished mud lips (Photo 3!)
                    dryClod = mix(dryClod, dryClod * 1.38 + vec3(0.022), edgeChip * smoothstep(0.45, 0.85, solidMask) * 0.45);
                    vec3 wetMud = m.colorC.rgb * mix(0.78, 1.18, finePerlin);
                    vec3 mudCol = mix(dryClod, wetMud, wetFilm * 0.82);

                    // Standing muddy water puddles reflect grazing silvery-blue sky cleanly (Photo 4!)
                    float ndotv = clamp(dot(baseN, V), 0.0, 1.0);
                    float fresnel = 0.05 + 0.95 * pow(1.0 - ndotv, 4.0);
                    vec3 skyReflect = mix(vec3(0.08, 0.11, 0.14), vec3(0.32, 0.42, 0.50), fresnel);
                    vec3 puddleWater = mix(vec3(0.024, 0.019, 0.014), skyReflect, clamp(0.18 + fresnel * 0.78, 0.0, 0.92));

                    s.albedo = mix(mudCol, puddleWater, puddlePool * 0.94);
                    s.roughness = mix(mix(0.88, 0.16, wetFilm * 0.90), 0.03, puddlePool);
                    s.specular  = mix(mix(0.20, 0.82, wetFilm * 0.90), 1.00, puddlePool);
                    // Flatten normal to dead-flat water plane inside standing puddles while keeping full 3D mud clods outside!
                    N = normalize(mix(N, baseN, puddlePool * 0.96));
                    // Don't darken bright sky-reflecting water puddles with cavity AO!
                    pomCreviceAO = mix(pomCreviceAO, 1.0, puddlePool * 0.92);
                }
                tint = vec3(1.0); // vertex alpha drives Perlin edge dissolve, not flat tint
            } else {
                // Cobblestones, Flagstones, Fractured Fieldstone & Clay Barrel Roofs (matching Reference Photos 1-4!):
                // 1) Pixel-exact per-stone geological rock identity (dark basalt / silver granite / warm iron-oxide ochre!)
                vec3 rockBase;
                if (rockSeed < 0.42) {
                    rockBase = mix(m.colorA.rgb, m.colorB.rgb, rockSeed / 0.42);
                } else if (rockSeed < 0.78) {
                    rockBase = mix(m.colorB.rgb, m.colorC.rgb, (rockSeed - 0.42) / 0.36);
                } else {
                    rockBase = mix(m.colorC.rgb, m.colorA.rgb, (rockSeed - 0.78) / 0.22);
                }
                // Subtle mineral speckle & macro weathering patches (never cuts across a single rock!)
                rockBase *= mix(0.84, 1.16, finePerlin) * mix(0.86, 1.14, macroPerlin);
                rockBase = clamp(trimHueShift(rockBase, (rockSeed - 0.5) * 0.14 + (macroPerlin - 0.5) * 0.08), 0.0, 1.0);

                // 2) Subtle crisp chipped/chiseled rock edge highlights strictly on raised stone corners (Photos 1-4!)
                vec3 chipCol = mix(rockBase * 1.42 + vec3(0.032), vec3(0.22, 0.21, 0.195), 0.25);
                s.albedo = mix(rockBase, chipCol, edgeChip * solidMask * 0.36);

                // 3) Worn stone crowns catch crisp grazing specular highlights while rough cleaved rocks stay matte
                float crownPolish = smoothstep(0.55, 0.90, trimHeight) * solidMask;
                s.roughness = clamp(0.76 + (microRgh - 0.5) * 0.26 - crownPolish * 0.32, 0.32, 0.96);
                s.specular  = mix(0.32, 0.56, crownPolish);

                // 4) Perlin Height-Blend for tight pitch-dark shadowed mortar soil & subtle olive moss tufts!
                float stoneH  = trimHeight * (0.45 + 0.55 * solidMask);
                float soilH   = 0.08 + midPerlin * 0.15 + (1.0 - solidMask) * 0.46;
                float mortarW = trimHeightBlend(soilH, stoneH, 0.055);

                float mossH = 0.14 + finePerlin * 0.32 + macroPerlin * 0.22 + (1.0 - solidMask) * 0.34;
                float mossW = trimHeightBlend(mossH, stoneH + 0.18, 0.065) * smoothstep(0.48, 0.74, macroPerlin);

                vec3 darkMortar = vec3(0.011, 0.009, 0.007) * mix(0.75, 1.25, finePerlin);
                vec3 oliveMoss  = vec3(0.022, 0.052, 0.010) * mix(0.75, 1.25, finePerlin);
                vec3 jointCol   = mix(darkMortar, oliveMoss, mossW * 0.85);
                float jointMask = max(mortarW, mossW * 0.85);

                s.albedo = mix(s.albedo, jointCol, jointMask * 0.96);
                s.roughness = mix(s.roughness, 0.97, jointMask * 0.94);
                s.specular  = mix(s.specular, 0.10, jointMask * 0.90);
            }

            // Road-edge organic dirt/mud encroachment via Perlin Height-Blend (individual stones poke cleanly out of verge earth!):
            if (v_Color.a < 0.98 && type != SURFACE_MUD) {
                float edgeFactor = clamp(1.0 - v_Color.a, 0.0, 1.0);
                float vergeH = edgeFactor * 0.95 + midPerlin * 0.40 + finePerlin * 0.16 - 0.14;
                float dirtBreak = trimHeightBlend(vergeH, trimHeight * 0.90 + 0.06, 0.10);
                vec3 vergeEarth = mix(vec3(0.070, 0.048, 0.025), vec3(0.048, 0.068, 0.020), smoothstep(0.42, 0.76, macroPerlin));
                s.albedo = mix(s.albedo, vergeEarth * mix(0.82, 1.18, finePerlin), dirtBreak * 0.94);
                s.roughness = mix(s.roughness, 0.96, dirtBreak * 0.90);
                s.specular  = mix(s.specular, 0.15, dirtBreak * 0.85);
                N = normalize(mix(N, baseN, dirtBreak * 0.65));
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
    float legacyPomFade = 1.0 - smoothstep(45.0, 110.0, camDist);
    float legacyAO = 1.0;
    mat3 tbnL = pomCotangentFrame(N, v_WorldPos, uv0);
    if (legacyPomFade > 0.01) {
        vec3 viewTSL = normalize(transpose(tbnL) * V);
        float hitL = 0.0;
        int legacySteps = int(mix(4.0, 12.0, 1.0 - smoothstep(14.0, 55.0, camDist)));
        // Estimate local convex curvature from screen-space normal vs position derivatives for curved SPOM on turrets/arches/columns
        float curv = clamp(baseNCurv * 0.18, 0.0, 0.55);
        if (curv > 0.12) {
            vec2 spomUV;
            if (!spomCurved2D(u_NormalMap, uv0, uv0Dx, uv0Dy, viewTSL, 0.042 * legacyPomFade, curv, legacySteps, spomUV, hitL)) {
#ifndef GBUFFER_OPAQUE
                discard;
#endif
            }
            uv0 = spomUV;
        } else {
            uv0 = pomRaymarch2D(u_NormalMap, uv0, uv0Dx, uv0Dy, viewTSL, 0.042 * legacyPomFade, legacySteps, hitL);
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
#ifndef GBUFFER_OPAQUE
    if (albedoSample.a - u_Material.alphaCutoff < bayerValue) {
        discard;
    }
#endif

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
