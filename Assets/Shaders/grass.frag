#version 450

// Opaque 3D Cubic-Bezier grass fragment shader (zero discard -> full Early-Z!).
// Ghost of Tsushima-inspired waxy curved-arch sheen, upward-filled meadow palette, and Foliage SSS backlighting (id = 13).

layout(push_constant) uniform GrassPush {
    mat4 viewProj;
    vec4 windParams;
    vec4 baseColorA;   // rgb = lush linear meadow grass base
    vec4 tipColorA;    // rgb = sunlit linear meadow tip
} pc;

layout(location = 0) in vec3 v_Normal;
layout(location = 1) in float v_T;
layout(location = 2) in float v_Edge;
layout(location = 3) flat in vec3 v_DryShadeCrush; // x = dryness [0..1], y = clump shade, z = crush [0..1]

layout(location = 0) out vec4 out_RT0; // RGB: albedo, A: glow (1 = no glow)
layout(location = 1) out vec4 out_RT1; // RGB: world normal, A: view roughness
layout(location = 2) out vec4 out_RT2; // R: roughness, G: specular, B: materialId (13/255), A: SSS translucency

void main() {
    // Thin double-sided foliage always keeps its upper-hemisphere normal (NEVER flip N into the ground on backfaces,
    // which would push RT shadow rays underground into the planet TLAS and turn foreground grass pitch dark!).
    float nLen2 = dot(v_Normal, v_Normal);
    vec3 N = (nLen2 > 1e-8 && !any(isnan(v_Normal))) ? (v_Normal * inversesqrt(nLen2)) : vec3(0.0, 1.0, 0.0);

    float dry = clamp(v_DryShadeCrush.x, 0.0, 1.0);
    float shade = clamp(v_DryShadeCrush.y, 0.4, 1.2);
    float crush = clamp(v_DryShadeCrush.z, 0.0, 1.0);

    // Rich natural Ghost of Tsushima chlorophyll palette (balanced green/blue ratio — never acid lime!)
    vec3 soilRoot = vec3(0.026, 0.044, 0.020);
    vec3 lushBase = pc.baseColorA.rgb;
    vec3 lushTip  = pc.tipColorA.rgb;
    vec3 dryBase  = vec3(0.115, 0.102, 0.046);
    vec3 dryTip   = vec3(0.225, 0.195, 0.088);

    vec3 baseCol = mix(lushBase, dryBase, dry);
    vec3 tipCol  = mix(lushTip,  dryTip,  dry);

    // Subtle central midrib + soft root ambient occlusion; crushed blades tuck naturally into understory
    float midrib = 1.0 - 0.08 * (1.0 - abs(v_Edge));
    float rootAo = mix(0.62, 1.06, smoothstep(0.0, 0.52, v_T)) * mix(1.0, 0.65, crush);
    vec3 col = mix(soilRoot, baseCol, smoothstep(0.0, 0.25, v_T));
    col = mix(col, tipCol, smoothstep(0.28, 1.0, v_T) * (1.0 - crush * 0.45));
    col *= shade * midrib * rootAo;
    if (any(isnan(col)) || any(isinf(col))) col = lushBase;

    // Silky waxy sheen along upright arched blades; crushed blades turn matte so they never glare
    float archSheen = smoothstep(0.28, 0.92, v_T) * (1.0 - crush * 0.85);
    float roughness = mix(0.82, 0.42, archSheen);
    float specular  = mix(0.14, 0.34, archSheen);
    float sss       = 0.65 * smoothstep(0.15, 0.92, v_T) * (1.0 - crush * 0.70);

    out_RT0 = vec4(clamp(col, 0.0, 1.0), 1.0);
    out_RT1 = vec4(N * 0.5 + 0.5, 0.0);
    out_RT2 = vec4(roughness, specular, 13.0 / 255.0, sss);
}
