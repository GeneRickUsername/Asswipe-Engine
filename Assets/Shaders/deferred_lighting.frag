#version 460

// Enable Ray Query extension for inline hardware raytracing
#extension GL_EXT_ray_query : require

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
    mat4 lightViewProj; // Kept for layout compatibility (unused by RT)
    vec4 params;        // x: innerCone, y: outerCone, z: shadowBias, w: unused
};

layout(std430, set = 0, binding = 5) readonly buffer LightBuffer {
    DirectLight lights[];
} u_LightBuffer;

layout(set = 0, binding = 6) uniform LightCounts {
    uint activeProbeCount;
    uint activeLightCount;
} u_Counts;

// =============================================================================
// SET 1: RAY TRACING ACCELERATION STRUCTURE
// =============================================================================
// Replaces u_SpotShadowMapArray and u_PointShadowMapArray
layout(set = 1, binding = 0) uniform accelerationStructureEXT u_TopLevelAS;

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
// HARDWARE RAY TRACED SHADOWS
// =============================================================================
float TraceShadowRay(vec3 worldPos, vec3 N, vec3 V, vec3 rayDir, float maxDistance, float distToCam) {
    // Surface normal facing relative to camera view
    float NdotV = max(dot(N, V), 0.0);
    
    // Scale bias linearly with distance, plus an extra push for surfaces facing away/grazing camera view
    float distBias = max(1.0, distToCam * 0.05); // Base multiplier grows with camera distance
    float angleBias = 1.0 + (1.0 - NdotV) * 2.0;  // Up to 3x push for grazing angles
    
    float normalCoeff = 0.05 * distBias * angleBias;
    float dirCoeff    = 0.02 * distBias;

    vec3 rayOrigin = worldPos + (N * normalCoeff) + (rayDir * dirCoeff);

    rayQueryEXT rayQuery;
    rayQueryInitializeEXT(
        rayQuery, 
        u_TopLevelAS, 
        gl_RayFlagsTerminateOnFirstHitEXT | gl_RayFlagsOpaqueEXT | gl_RayFlagsSkipClosestHitShaderEXT,
        0xFF,
        rayOrigin, 
        0.001,                             // Keep tMin small since rayOrigin was already moved
        rayDir, 
        maxDistance - (dirCoeff * 2.0)     // Adjust maxDistance proportionally
    );

    while (rayQueryProceedEXT(rayQuery)) {}

    return (rayQueryGetIntersectionTypeEXT(rayQuery, true) == gl_RayQueryCommittedIntersectionNoneEXT) ? 1.0 : 0.0;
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
    vec3 V = normalize(pc.cameraPos.xyz - worldPos);
    float distToCam = length(worldPos - pc.cameraPos.xyz);

    // Surface materials (gbuffer.frag) write RT2 = (roughness, metallic, surface type + 1, specular). B = 0 (or anything
    // outside 1..5) means the pixel came from another shader, and those keep the plain diffuse lighting they had.
    vec4 surface = texelFetch(u_RT2, pixelCoord, 0);
    uint surfaceId = uint(surface.b * 255.0 + 0.5);
    bool hasSurface = surfaceId >= 1u && surfaceId <= 5u;
    float roughness = max(surface.r, 0.04);
    float metallic = hasSurface ? surface.g : 0.0;
    // No image-based lighting yet, so a fully metallic surface keeps some diffuse instead of going black.
    float diffuseWeight = mix(1.0, 0.3, metallic);
    vec3 F0 = mix(vec3(0.04), albedo, metallic);
    float shininess = clamp(2.0 / (roughness * roughness * roughness * roughness) - 2.0, 1.0, 2048.0);

    // 1. EVALUATE DIRECT LIGHTING
    vec3 directAccumulation = vec3(0.0);
    for (uint i = 0; i < u_Counts.activeLightCount; ++i) {
        DirectLight light = u_LightBuffer.lights[i];
        uint lightType = uint(light.position.w);

        vec3 L;
        float attenuation = 1.0;
        float maxDistance = 10000.0; // Arbitrary high distance for directional rays

        if (lightType == 0) { // Directional Light
            L = normalize(-light.direction.xyz);
        } 
        else if (lightType == 1) { // Point Light
            vec3 lightVec = light.position.xyz - worldPos;
            float dist = length(lightVec);
            if (dist > light.direction.w) continue;

            L = lightVec / dist;
            maxDistance = dist;
            attenuation = 1.0 / (1.0 + 0.09 * dist + 0.032 * dist * dist);
        } 
        else if (lightType == 2) { // Spot Light
            vec3 lightVec = light.position.xyz - worldPos;
            float dist = length(lightVec);
            if (dist > light.direction.w) continue;

            L = lightVec / dist;
            maxDistance = dist;
            attenuation = 1.0 / (1.0 + 0.09 * dist + 0.032 * dist * dist);

            float theta = dot(-L, normalize(light.direction.xyz));
            float epsilon = light.params.x - light.params.y;
            float spotIntensity = clamp((theta - light.params.y) / epsilon, 0.0, 1.0);
            attenuation *= spotIntensity;
        }

        // Early backface culling: skip raytracing if the surface faces away from the light
        float NdotL = max(dot(N, L), 0.0);
        float shadowFactor = 0.0;

        if (NdotL > 0.0) {
            shadowFactor = TraceShadowRay(worldPos, N, V, L, maxDistance, distToCam);
        }

        vec3 radiance = light.color.rgb * light.color.a * attenuation;
        directAccumulation += albedo * radiance * NdotL * shadowFactor * diffuseWeight;

        if (hasSurface && shadowFactor > 0.0) {
            // Normalised Blinn-Phong highlight, scaled by the surface's specular intensity.
            vec3 H = normalize(L + V);
            float spec = pow(max(dot(N, H), 0.0), shininess) * (shininess + 8.0) / 25.1327;
            directAccumulation += F0 * spec * surface.a * radiance * NdotL * shadowFactor;
        }
    }

    // 2. EVALUATE INDIRECT LIGHTING (SH CASCADES)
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
    // debugColor = N * 0.5 + 0.5;
    // debugColor = albedo;
    debugColor = directAccumulation;
    out_Color = vec4(debugColor, 1.0);
}