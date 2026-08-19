#version 450

layout(set = 0, binding = 0) uniform sampler2D u_RT0;
layout(set = 0, binding = 1) uniform sampler2D u_RT1;
layout(set = 0, binding = 2) uniform sampler2D u_RT2;
layout(set = 0, binding = 3) uniform sampler2D u_DepthMap;

struct MaterialSpecData {
    vec3 specularColor;
    float anisotropicFactor;
};

layout(set = 0, binding = 4) uniform LightData {
    vec4 positionWS;
    vec4 color;
    float radius;
} u_Light;

// Material Specular Parameter Lookup Table (256 Entries indexed by RT2.B)
layout(set = 0, binding = 5) uniform MaterialLUT {
    MaterialSpecData materials[256];
} u_MaterialLUT;

layout(location = 0) out vec4 out_DiffuseLight;
layout(location = 1) out vec4 out_SpecularLight;

void main() {
    ivec2 pixelCoord = ivec2(gl_FragCoord.xy);
    
    vec4 rt1 = texelFetch(u_RT1, pixelCoord, 0);
    vec4 rt2 = texelFetch(u_RT2, pixelCoord, 0);

    vec3 N = rt1.rgb * 2.0 - 1.0;
    float roughness = rt2.r;
    uint materialID = uint(rt2.b * 255.0);
    float specIntensity = rt2.a;

    // Fetch Material-Specific Colored Specular Vector via ID LUT
    MaterialSpecData matData = u_MaterialLUT.materials[materialID];
    vec3 specularRGB = matData.specularColor * specIntensity;

    // Evaluate Diffuse (Lambert) and Specular (Normalized Blinn-Phong)
    // ... Light Shading Calculations ...

    out_DiffuseLight = vec4(1.0); // Diffuse Buffer
    out_SpecularLight = vec4(specularRGB, 1.0); // Specular Buffer
}