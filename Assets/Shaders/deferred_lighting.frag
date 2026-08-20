#version 450

layout(set = 0, binding = 0) uniform sampler2D u_RT0;      // Albedo (RGB) + Decal Mask (A)
layout(set = 0, binding = 1) uniform sampler2D u_RT1;      // Encoded World Normals [0, 1]
layout(set = 0, binding = 2) uniform sampler2D u_RT2;      // Roughness (R), Material ID (G), Specular Intensity (B)
layout(set = 0, binding = 3) uniform sampler2D u_DepthMap; // Depth Buffer

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color;

// Dynamic Light Uniforms (Can be moved to Push Constants / Uniform Buffer)
const vec3 SunDirection = normalize(vec3(0.5, 1.0, 0.3));
const vec3 SunColor     = vec3(1.2, 1.1, 0.9);

// L2 Spherical Harmonics Coefficients for Ambient/Irradiance Sky Model
// (Normally fetched from an Irradiance Atlas generated via SH)
const vec3 L00  = vec3(0.3, 0.4, 0.5);   // DC
const vec3 L1m1 = vec3(0.0, -0.1, 0.0);  // Y
const vec3 L10  = vec3(0.1, 0.1, 0.2);   // Z
const vec3 L11  = vec3(0.0, 0.1, 0.0);   // X

// Reconstructs irradiance from 2nd Order Spherical Harmonics
vec3 EvaluateSHIrradiance(vec3 N) {
    // SH Basis evaluation constants
    const float C1 = 0.429043;
    const float C2 = 0.511664;

    return C2 * (L11 * N.x + L1m1 * N.y + L10 * N.z) + C1 * L00;
}

void main() {
    ivec2 pixelCoord = ivec2(gl_FragCoord.xy);

    // 1. Unpack G-Buffer Targets
    vec4 albedoData    = texelFetch(u_RT0, pixelCoord, 0);
    vec4 normalData    = texelFetch(u_RT1, pixelCoord, 0);
    vec4 materialData  = texelFetch(u_RT2, pixelCoord, 0);
    float depth        = texelFetch(u_DepthMap, pixelCoord, 0).r;

    // Discard background/sky pixels if nothing was rendered to depth
    if (depth >= 1.0) {
        out_Color = vec4(albedoData.rgb, 1.0);
        return;
    }

    vec3 albedo            = albedoData.rgb;
    vec3 N                 = normalize(normalData.rgb * 2.0 - 1.0); // Decode normals [-1, 1]
    float roughness        = materialData.r;
    float specularIntensity = materialData.b;

    // View direction vector (simplified orthogonal view approximation for full-screen pass)
    vec3 V = vec3(0.0, 0.0, 1.0);

    // =========================================================================
    // 2. GLOBAL ILLUMINATION / AMBIENT PASS (Spherical Harmonics Approximation)
    // =========================================================================
    vec3 ambientIrradiance = EvaluateSHIrradiance(N);
    vec3 ambientDiffuse    = albedo * ambientIrradiance;

    // =========================================================================
    // 3. DIRECTIONAL SUN LIGHTING (Lambertian Diffuse + Blinn-Phong Specular)
    // =========================================================================
    vec3 L = normalize(SunDirection);
    vec3 H = normalize(L + V);

    // Diffuse Component (NdotL)
    float NdotL      = max(dot(N, L), 0.0);
    vec3 sunDiffuse  = albedo * SunColor * NdotL;

    // Specular Component (Blinn-Phong)
    float shininess   = mix(128.0, 2.0, roughness); // Roughness to Specular Exponent mapping
    float NdotH       = max(dot(N, H), 0.0);
    float specFactor  = pow(NdotH, shininess) * NdotL;
    vec3 sunSpecular  = SunColor * specFactor * specularIntensity;

    // =========================================================================
    // 4. COMBINE & FINAL OUTPUT
    // =========================================================================
    vec3 finalColor = ambientDiffuse + sunDiffuse + sunSpecular;

    out_Color = vec4(finalColor, 1.0);
}