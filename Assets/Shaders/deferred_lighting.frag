#version 450

// Set 0 Bindings
layout(set = 0, binding = 0) uniform sampler2D u_RT0;      // Albedo
layout(set = 0, binding = 1) uniform sampler2D u_RT1;      // World Normal
layout(set = 0, binding = 2) uniform sampler2D u_RT2;      // Material Info
layout(set = 0, binding = 3) uniform sampler2D u_DepthMap; // Native Depth

// Set 0 Light Data SSBOs
struct GpuLightProbeData {
    vec4 position; // xyz: World Pos, w: 1.0
    vec4 L0_0;
    vec4 L1_m1, L1_0, L1_p1;
    vec4 L2_m2, L2_m1, L2_0, L2_p1, L2_p2;
};

struct GpuLightData {
    vec4 positionWS;  // xyz: World Pos, w: Range
    vec4 color;       // rgb: Color * Intensity, w: LightType
    vec4 directionWS; // xyz: Normalized Direction, w: Inner Cone Cosine
    vec4 spotParams;  // x: Outer Cone Cosine, y: Shadow Index, zw: Padding
};

layout(std430, set = 0, binding = 4) readonly buffer ProbeBuffer {
    GpuLightProbeData probes[];
} u_ProbeBuffer;

layout(std430, set = 0, binding = 5) readonly buffer LightBuffer {
    GpuLightData lights[];
} u_LightBuffer;

// Uniform block for active counts
layout(set = 0, binding = 6) uniform LightCounts {
    uint activeProbeCount;
    uint activeLightCount;
} u_Counts;

layout(location = 0) out vec4 out_Color;

vec3 EvaluateSHIrradiance(vec3 N, uint probeIndex) {
    const float Y00  = 0.282095;
    const float Y1m1 = 0.488603 * N.y;
    const float Y10  = 0.488603 * N.z;
    const float Y11  = 0.488603 * N.x;
    const float Y2m2 = 1.092548 * N.x * N.y;
    const float Y2m1 = 1.092548 * N.y * N.z;
    const float Y20  = 0.315392 * (3.0 * N.z * N.z - 1.0);
    const float Y21  = 1.092548 * N.x * N.z;
    const float Y22  = 0.546274 * (N.x * N.x - N.y * N.y);

    GpuLightProbeData p = u_ProbeBuffer.probes[probeIndex];

    vec3 irradiance = 
        p.L0_0.rgb  * Y00  + p.L1_m1.rgb * Y1m1 +
        p.L1_0.rgb  * Y10  + p.L1_p1.rgb * Y11  +
        p.L2_m2.rgb * Y2m2 + p.L2_m1.rgb * Y2m1 +
        p.L2_0.rgb  * Y20  + p.L2_p1.rgb * Y21  +
        p.L2_p2.rgb * Y22;

    return max(irradiance, vec3(0.0));
}

void main() {
    ivec2 pixelCoord = ivec2(gl_FragCoord.xy);
    float depth = texelFetch(u_DepthMap, pixelCoord, 0).r;

    if (depth >= 1.0) {
        vec4 albedoData = texelFetch(u_RT0, pixelCoord, 0);
        out_Color = vec4(albedoData.rgb, 1.0);
        return;
    }

    vec3 albedo = texelFetch(u_RT0, pixelCoord, 0).rgb;
    vec3 N      = normalize(texelFetch(u_RT1, pixelCoord, 0).rgb * 2.0 - 1.0);

    // Evaluate first probe (or loop/interpolate across u_Counts.activeProbeCount)
    vec3 ambientLighting = albedo;
    if (u_Counts.activeProbeCount > 0) {
        ambientLighting = albedo * EvaluateSHIrradiance(N, 0);
    }

    out_Color = vec4(ambientLighting, 1.0);
}