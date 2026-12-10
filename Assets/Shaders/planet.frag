#version 450

layout(set = 0, binding = 0) uniform sampler2D u_AlbedoMap;
layout(set = 0, binding = 1) uniform sampler2D u_NormalMap;
layout(set = 0, binding = 2) uniform sampler2D u_BayerMatrixMap; // 8x8 Bayer Matrix

layout(location = 0) in vec3 v_WorldPos;
layout(location = 1) in vec3 v_Normal;
layout(location = 2) in vec2 v_UV;

// RT Outputs
layout(location = 0) out vec4 out_RT0; // RGB: albedo, A: opacity / transmittance
layout(location = 1) out vec4 out_RT1; // RGB: encoded normal, A: view-dependent roughness
layout(location = 2) out vec4 out_RT2; // R: roughness, G: specular, B: material ID, A: SSS translucency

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

    out_RT0 = vec4(albedoSample.rgb, 1.0); // RT0
    out_RT1 = vec4(N * 0.5 + 0.5, 0.0);     // RT1
    out_RT2 = vec4(u_Material.roughness, 0.5, float(u_Material.materialID) / 255.0, 0.0); // RT2
}