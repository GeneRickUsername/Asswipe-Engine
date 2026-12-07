#version 450

layout(set = 0, binding = 0) uniform sampler2D u_AlbedoMap;
layout(set = 0, binding = 1) uniform sampler2D u_NormalMap;
layout(set = 0, binding = 2) uniform sampler2D u_BayerMatrixMap; // 8x8 Bayer Matrix

layout(location = 0) in vec3 v_WorldPos;
layout(location = 1) in vec3 v_Normal;
layout(location = 2) in vec2 v_UV;
layout(location = 3) in vec4 v_Color; // vertex colour (imported meshes: white; map brushes: their colour)

// RT Outputs
layout(location = 0) out vec4 out_RT0; // RGB: Projected Albedo/Cubemap, A: Decal Mask
layout(location = 1) out vec4 out_RT1; // RGB: Encoded Normal, A: Cubemap Specular Mask
layout(location = 2) out vec4 out_RT2; // R: Roughness, G: Opacity, B: Material ID, A: Specular Intensity

layout(push_constant) uniform MaterialConstants {
    uint materialID;
    float roughness;
    float alphaCutoff;
} u_Material;

void main() {
    // Bayer Matrix Dither Alpha Test (Fox Engine LOD/Alpha Transition Style)
    ivec2 screenCoord = ivec2(gl_FragCoord.xy) % 8;
    float bayerValue = texelFetch(u_BayerMatrixMap, screenCoord, 0).r;
    
    vec4 albedoSample = texture(u_AlbedoMap, v_UV);
    if (albedoSample.a - u_Material.alphaCutoff < bayerValue) {
        discard;
    }

    vec3 N = normalize(v_Normal);

    vec3 tint = v_Color.a > 0.001 ? clamp(v_Color.rgb, 0.0, 1.0) : vec3(1.0);
    out_RT0 = vec4(albedoSample.rgb * tint, 1.0); // RT0
    out_RT1 = vec4(N * 0.5 + 0.5, 1.0);     // RT1
    out_RT2 = vec4(u_Material.roughness, 1.0, float(u_Material.materialID) / 255.0, 1.0); // RT2
}