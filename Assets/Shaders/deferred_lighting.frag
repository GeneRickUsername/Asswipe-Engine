#version 450

// =============================================================================
// SET 0: G-BUFFER SAMPLERS & SHADING DATA
// =============================================================================
layout(set = 0, binding = 0) uniform sampler2D u_RT0;      // Albedo (RGB)
layout(set = 0, binding = 1) uniform sampler2D u_RT1;      // World Normal (RGB)
layout(set = 0, binding = 2) uniform sampler2D u_RT2;      // Material Info (Roughness, Metallic, etc.)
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

struct DirectLight {
    vec4 position;      // xyz: position, w: type (0=Dir, 1=Point, 2=Spot)
    vec4 direction;     // xyz: forward direction, w: range
    vec4 color;         // rgb: color, a: intensity
    mat4 lightViewProj; // Matrix for Spot/Directional light space projection
    vec4 params;        // x: innerCone, y: outerCone, z: shadowBias, w: shadowMapIndex
};

layout(std430, set = 0, binding = 5) readonly buffer LightBuffer {
    DirectLight lights[];
} u_LightBuffer;

layout(set = 0, binding = 6) uniform LightCounts {
    uint activeProbeCount;
    uint activeLightCount;
} u_Counts;

// =============================================================================
// SET 1: SHADOW MAPS
// =============================================================================
layout(set = 1, binding = 0) uniform sampler2DShadow u_SpotShadowMap;
layout(set = 1, binding = 1) uniform samplerCubeShadow u_PointShadowMap;

// =============================================================================
// PUSH CONSTANTS & OUTPUTS
// =============================================================================
layout(push_constant) uniform PushConstants {
    mat4 invViewProj;
    vec4 cameraPos;
    vec4 cascadeGridParams[3]; // x: Spacing, y: GridDimension, zw: Padding
} pc;

layout(location = 0) out vec4 out_Color;

// Reconstruct World Position from native hardware depth buffer
vec3 ReconstructWorldPos(vec2 uv, float depth) {
    vec4 clipPos = vec4(uv * 2.0 - 1.0, depth, 1.0);
    vec4 worldPos = pc.invViewProj * clipPos;
    return worldPos.xyz / worldPos.w;
}

// =============================================================================
// INDIRECT SH LIGHTING (Ramamoorthi & Hanrahan L2)
// =============================================================================
vec3 EvaluateSHIrradiance(vec3 N, uint probeIndex) {
    const float C1 = 0.429043;
    const float C2 = 0.511664;
    const float C3 = 0.743125;
    const float C4 = 0.886227;
    const float C5 = 0.247708;

    GpuLightProbeData p = u_ProbeBuffer.probes[probeIndex];

    vec3 irradiance = C4 * p.L0_0.rgb 
                    - C2 * (N.y * p.L1_m1.rgb + N.z * p.L1_0.rgb + N.x * p.L1_p1.rgb);

    irradiance += C1 * (N.x * N.y * p.L2_m2.rgb + N.y * N.z * p.L2_m1.rgb + N.x * N.z * p.L2_p1.rgb)
                + C3 * (N.z * N.z - 0.333333) * p.L2_0.rgb
                + C5 * (N.x * N.x - N.y * N.y) * p.L2_p2.rgb;

    return max(irradiance, vec3(0.0));
}

vec3 SampleCascadeTrilinear(vec3 worldPos, vec3 N, uint cascadeIdx) {
    float spacing   = pc.cascadeGridParams[cascadeIdx].x;
    uint gridDim    = uint(pc.cascadeGridParams[cascadeIdx].y);
    uint gridVolume = gridDim * gridDim * gridDim;
    uint baseOffset = cascadeIdx * gridVolume;

    vec3 localPos = (worldPos - pc.cameraPos.xyz) / spacing + vec3(float(gridDim) * 0.5);
    vec3 gridBase = floor(localPos);
    vec3 alpha    = fract(localPos);

    uvec3 baseMin = uvec3(clamp(gridBase, vec3(0.0), vec3(float(gridDim - 1))));
    uvec3 baseMax = uvec3(clamp(gridBase + vec3(1.0), vec3(0.0), vec3(float(gridDim - 1))));

    vec3 accumulatedColor = vec3(0.0);

    for (int z = 0; z <= 1; z++) {
        for (int y = 0; y <= 1; y++) {
            for (int x = 0; x <= 1; x++) {
                uvec3 probeCoord = uvec3(
                    x == 0 ? baseMin.x : baseMax.x,
                    y == 0 ? baseMin.y : baseMax.y,
                    z == 0 ? baseMin.z : baseMax.z
                );

                uint flatProbeIdx = baseOffset + (probeCoord.z * gridDim * gridDim + probeCoord.y * gridDim + probeCoord.x);

                float w = (x == 0 ? (1.0 - alpha.x) : alpha.x) *
                          (y == 0 ? (1.0 - alpha.y) : alpha.y) *
                          (z == 0 ? (1.0 - alpha.z) : alpha.z);

                accumulatedColor += EvaluateSHIrradiance(N, flatProbeIdx) * w;
            }
        }
    }

    return accumulatedColor;
}

// =============================================================================
// DIRECT SHADOWS & LIGHTING
// =============================================================================
float ComputeShadow2D(vec3 worldPos, vec3 N, DirectLight light) {
    vec4 lightSpacePos = light.lightViewProj * vec4(worldPos, 1.0);
    vec3 projCoords = lightSpacePos.xyz / lightSpacePos.w;
    
    projCoords.xy = projCoords.xy * 0.5 + 0.5;

    if (projCoords.z < 0.0 || projCoords.z > 1.0 || projCoords.x < 0.0 || projCoords.x > 1.0 || projCoords.y < 0.0 || projCoords.y > 1.0) {
        return 1.0;
    }

    vec3 L = normalize(light.position.xyz - worldPos);
    float bias = max(light.params.z * (1.0 - dot(N, L)), light.params.z * 0.1);
    float currentDepth = projCoords.z - bias;

    float shadow = 0.0;
    vec2 texelSize = 1.0 / textureSize(u_SpotShadowMap, 0);
    for (int x = -1; x <= 1; ++x) {
        for (int y = -1; y <= 1; ++y) {
            vec2 offset = vec2(x, y) * texelSize;
            shadow += texture(u_SpotShadowMap, vec3(projCoords.xy + offset, currentDepth));
        }
    }
    return shadow / 9.0;
}

float ComputePointShadow(vec3 worldPos, vec3 N, DirectLight light) {
    vec3 lightToWorld = worldPos - light.position.xyz;
    float currentDepth = length(lightToWorld);
    
    if (currentDepth >= light.direction.w) return 1.0;

    float normalizedDepth = currentDepth / light.direction.w;
    float bias = max(light.params.z * 2.0 * (1.0 - dot(N, normalize(-lightToWorld))), light.params.z);
    
    return texture(u_PointShadowMap, vec4(lightToWorld, normalizedDepth - bias));
}

// =============================================================================
// MAIN EXECUTION PASS
// =============================================================================
void main() {
    ivec2 pixelCoord = ivec2(gl_FragCoord.xy);
    vec2 uv = gl_FragCoord.xy / vec2(textureSize(u_DepthMap, 0));
    float depth = texelFetch(u_DepthMap, pixelCoord, 0).r;

    // Background / Sky Handling
    if (depth >= 1.0) {
        out_Color = texelFetch(u_RT0, pixelCoord, 0);
        return;
    }

    vec3 debugColor = vec3(0.0);
    vec3 albedo   = texelFetch(u_RT0, pixelCoord, 0).rgb;
    vec3 N        = normalize(texelFetch(u_RT1, pixelCoord, 0).rgb * 2.0 - 1.0);
    vec3 worldPos = ReconstructWorldPos(uv, depth);

    // 1. EVALUATE DIRECT LIGHTING
    vec3 directAccumulation = vec3(0.0);
    for (uint i = 0; i < u_Counts.activeLightCount; ++i) {
        DirectLight light = u_LightBuffer.lights[i];
        uint lightType = uint(light.position.w);

        vec3 L;
        float attenuation = 1.0;
        float shadowFactor = 1.0;

        if (lightType == 0) { // Directional
            L = normalize(-light.direction.xyz);
            shadowFactor = ComputeShadow2D(worldPos, N, light);
        } 
        else if (lightType == 1) { // Point
            vec3 lightVec = light.position.xyz - worldPos;
            float dist = length(lightVec);
            if (dist > light.direction.w) continue;

            L = lightVec / dist;
            attenuation = 1.0 / (1.0 + 0.09 * dist + 0.032 * dist * dist);
            shadowFactor = ComputePointShadow(worldPos, N, light);
        } 
        else if (lightType == 2) { // Spot
            vec3 lightVec = light.position.xyz - worldPos;
            float dist = length(lightVec);
            if (dist > light.direction.w) continue;

            L = lightVec / dist;
            attenuation = 1.0 / (1.0 + 0.09 * dist + 0.032 * dist * dist);

            float theta = dot(-L, normalize(light.direction.xyz));
            float epsilon = light.params.x - light.params.y;
            float spotIntensity = clamp((theta - light.params.y) / epsilon, 0.0, 1.0);
            attenuation *= spotIntensity;

            shadowFactor = ComputeShadow2D(worldPos, N, light);
        }

        float NdotL = max(dot(N, L), 0.0);
        vec3 radiance = light.color.rgb * light.color.a * attenuation;
        directAccumulation += albedo * radiance * NdotL * shadowFactor;
        debugColor = vec3(shadowFactor);
    }

    // 2. EVALUATE INDIRECT LIGHTING (SH CASCAEDS)
    float distToCam = length(worldPos - pc.cameraPos.xyz);
    uint cascadeIdx = 0;
    if (distToCam > 32.0) {
        cascadeIdx = 2;
    } else if (distToCam > 8.0) {
        cascadeIdx = 1;
    }

    vec3 indirectLighting = vec3(0.0);
    if (u_Counts.activeProbeCount > 0) {
        indirectLighting = albedo * SampleCascadeTrilinear(worldPos, N, cascadeIdx);
    } else {
        indirectLighting = albedo * 0.05; // Fallback ambient floor
    }

    // 3. COMPOSITE DIRECT + INDIRECT
    //out_Color = vec4(directAccumulation + indirectLighting, 1.0);
    out_Color = vec4(directAccumulation, 1.0); 
}