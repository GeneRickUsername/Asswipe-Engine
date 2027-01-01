#version 450

// Opaque 3D Cubic-Bezier grass fragment shader (zero discard -> full Early-Z!).
// Writes MGSV / Fox Engine G-buffer with Foliage SSS backlighting (materialId = 13).

layout(push_constant) uniform GrassPush {
    mat4 viewProj;
    vec4 windParams;
    vec4 baseColorA;   // rgb = lush linear meadow grass base
    vec4 tipColorA;    // rgb = sunlit linear meadow tip
} pc;

layout(location = 0) in vec3 v_Normal;
layout(location = 1) in float v_T;
layout(location = 2) in float v_Edge;
layout(location = 3) flat in vec2 v_DryShade; // x = dryness [0..1], y = clump shade

layout(location = 0) out vec4 out_RT0; // RGB: albedo, A: glow (1 = no glow)
layout(location = 1) out vec4 out_RT1; // RGB: world normal, A: view roughness
layout(location = 2) out vec4 out_RT2; // R: roughness, G: specular, B: materialId (13/255), A: SSS translucency

void main() {
    vec3 N = normalize(v_Normal);
    if (!gl_FrontFacing) N = -N;

    float dry = v_DryShade.x;
    float shade = v_DryShade.y;

    // Linear HDR grass palette: earthy dark root -> rich meadow green mid -> warm sunlit tip (golden ochre in savannah/steppe)
    vec3 soilRoot = vec3(0.036, 0.030, 0.016);
    vec3 lushBase = pc.baseColorA.rgb;
    vec3 lushTip  = pc.tipColorA.rgb;
    vec3 dryBase  = vec3(0.135, 0.102, 0.036);
    vec3 dryTip   = vec3(0.265, 0.205, 0.072);

    vec3 baseCol = mix(lushBase, dryBase, dry);
    vec3 tipCol  = mix(lushTip,  dryTip,  dry);

    // Subtle central midrib rib shading + strong root ambient occlusion grounding blades into soil
    float midrib = 1.0 - 0.10 * (1.0 - abs(v_Edge));
    float rootAo = mix(0.58, 1.04, smoothstep(0.0, 0.62, v_T));
    vec3 col = mix(soilRoot, baseCol, smoothstep(0.0, 0.28, v_T));
    col = mix(col, tipCol, smoothstep(0.32, 1.0, v_T));
    col *= shade * midrib * rootAo;

    float roughness = mix(0.86, 0.54, v_T); // waxy sheen near tips, matte near soil root
    float specular = mix(0.12, 0.24, v_T);
    float sss = 0.70 * smoothstep(0.15, 0.95, v_T); // glowing backlit meadow tips via SurfaceLighting row 13!

    out_RT0 = vec4(clamp(col, 0.0, 1.0), 1.0);
    out_RT1 = vec4(N * 0.5 + 0.5, 0.0);
    out_RT2 = vec4(roughness, specular, 13.0 / 255.0, sss);
}
