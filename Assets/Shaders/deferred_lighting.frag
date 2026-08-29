#version 450

// Set 0 Samplers
layout(set = 0, binding = 0) uniform sampler2D u_RT0;      // Albedo
layout(set = 0, binding = 1) uniform sampler2D u_RT1;      // World Normal
layout(set = 0, binding = 2) uniform sampler2D u_RT2;      // Material Info
layout(set = 0, binding = 3) uniform sampler2D u_DepthMap; // Native Depth

struct GpuLightProbeData {
    vec4 position; // xyz: World Pos, w: 1.0
    vec4 L0_0;
    vec4 L1_m1, L1_0, L1_p1;
    vec4 L2_m2, L2_m1, L2_0, L2_p1, L2_p2;
};

layout(std430, set = 0, binding = 4) readonly buffer ProbeBuffer {
    GpuLightProbeData probes[];
} u_ProbeBuffer;

layout(set = 0, binding = 6) uniform LightCounts {
    uint activeProbeCount;
    uint activeLightCount;
} u_Counts;

layout(location = 0) out vec4 out_Color;

// Push Constants containing camera transformations & cascade grid configs
layout(push_constant) uniform PushConstants {
    mat4 invViewProj;
    vec4 cameraPos;
    vec4 cascadeGridParams[3]; // x: Spacing, y: GridDimension (e.g., 8), zw: Padding
} pc;

// Direct SH Irradiance evaluation for a surface normal N using standard Cosine Convolution factors
vec3 EvaluateSHIrradiance(vec3 N, uint probeIndex) {
    const float Y00  = 0.282095 * 3.141593;           // Band 0 with cosine convolution (A0 = pi)
    const float Y1m1 = -0.488603 * 2.094395 * N.y;   // Band 1 with cosine convolution (A1 = 2pi/3)
    const float Y10  =  0.488603 * 2.094395 * N.z;
    const float Y11  = -0.488603 * 2.094395 * N.x;
    const float Y2m2 =  1.092548 * 0.785398 * N.x * N.y; // Band 2 with cosine convolution (A2 = pi/4)
    const float Y2m1 = -1.092548 * 0.785398 * N.y * N.z;
    const float Y20  =  0.315392 * 0.785398 * (3.0 * N.z * N.z - 1.0);
    const float Y2p1 = -1.092548 * 0.785398 * N.x * N.z;
    const float Y2p2 =  0.546274 * 0.785398 * (N.x * N.x - N.y * N.y);

    GpuLightProbeData p = u_ProbeBuffer.probes[probeIndex];

    vec3 irradiance = 
        p.L0_0.rgb  * Y00  + p.L1_m1.rgb * Y1m1 +
        p.L1_0.rgb  * Y10  + p.L1_p1.rgb * Y11  +
        p.L2_m2.rgb * Y2m2 + p.L2_m1.rgb * Y2m1 +
        p.L2_0.rgb  * Y20  + p.L2_p1.rgb * Y2p1 +
        p.L2_p2.rgb * Y2p2;

    return max(irradiance, vec3(0.0));
}

// Reconstruct World Position from hardware depth buffer
vec3 ReconstructWorldPos(vec2 uv, float depth) {
    vec4 clipPos = vec4(uv * 2.0 - 1.0, depth, 1.0);
    vec4 worldPos = pc.invViewProj * clipPos;
    return worldPos.xyz / worldPos.w;
}

// Performs trilinear interpolation across 8 surrounding grid probes in an active cascade
vec3 SampleCascadeTrilinear(vec3 worldPos, vec3 N, uint cascadeIdx) {
    float spacing = pc.cascadeGridParams[cascadeIdx].x;
    uint gridDim  = uint(pc.cascadeGridParams[cascadeIdx].y);
    uint gridVolume = gridDim * gridDim * gridDim;
    uint baseProbeOffset = cascadeIdx * gridVolume;

    // Local position relative to camera grid center
    vec3 localPos = (worldPos - pc.cameraPos.xyz) / spacing + vec3(float(gridDim) * 0.5);
    vec3 gridBase = floor(localPos);
    vec3 alpha = fract(localPos); // Fractional interpolation weights

    uvec3 baseMin = uvec3(clamp(gridBase, vec3(0.0), vec3(float(gridDim - 1))));
    uvec3 baseMax = uvec3(clamp(gridBase + vec3(1.0), vec3(0.0), vec3(float(gridDim - 1))));

    vec3 accumulatedColor = vec3(0.0);

    // Filter over 8 surrounding probes
    for (int z = 0; z <= 1; z++) {
        for (int y = 0; y <= 1; y++) {
            for (int x = 0; x <= 1; x++) {
                uvec3 probeCoord = uvec3(
                    x == 0 ? baseMin.x : baseMax.x,
                    y == 0 ? baseMin.y : baseMax.y,
                    z == 0 ? baseMin.z : baseMax.z
                );

                // Flatten 3D coordinate to 1D SSBO index
                uint flatProbeIdx = baseProbeOffset + (probeCoord.z * gridDim * gridDim + probeCoord.y * gridDim + probeCoord.x);

                float w = (x == 0 ? (1.0 - alpha.x) : alpha.x) *
                          (y == 0 ? (1.0 - alpha.y) : alpha.y) *
                          (z == 0 ? (1.0 - alpha.z) : alpha.z);

                accumulatedColor += EvaluateSHIrradiance(N, flatProbeIdx) * w;
            }
        }
    }

    return accumulatedColor;
}

void main() {
    ivec2 pixelCoord = ivec2(gl_FragCoord.xy);
    vec2 uv = gl_FragCoord.xy / vec2(textureSize(u_DepthMap, 0));
    float depth = texelFetch(u_DepthMap, pixelCoord, 0).r;

    // Background / Sky pass
    if (depth >= 1.0) {
        out_Color = texelFetch(u_RT0, pixelCoord, 0);
        return;
    }

    vec3 albedo   = texelFetch(u_RT0, pixelCoord, 0).rgb;
    vec3 N        = normalize(texelFetch(u_RT1, pixelCoord, 0).rgb * 2.0 - 1.0);
    vec3 worldPos = ReconstructWorldPos(uv, depth);

    // Select cascade level based on distance from camera
    float distToCam = length(worldPos - pc.cameraPos.xyz);
    uint cascadeIdx = 0;
    if (distToCam > 32.0) {
        cascadeIdx = 2; // Far cascade (e.g., spacing = 8.0m)
    } else if (distToCam > 8.0) {
        cascadeIdx = 1; // Mid cascade (e.g., spacing = 2.0m)
    } // Cascade 0: Near cascade (e.g., spacing = 0.5m)

    vec3 indirectLighting = vec3(0.0);
    if (u_Counts.activeProbeCount > 0) {
        indirectLighting = albedo * SampleCascadeTrilinear(worldPos, N, cascadeIdx);
    } else {
        indirectLighting = albedo * 0.1; // Ambient fallback
    }

    out_Color = vec4(indirectLighting, 1.0);
}