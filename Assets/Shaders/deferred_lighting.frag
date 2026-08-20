#version 450

struct LightData {
    vec4 positionWS;  // xyz = World Pos, w = Range/Radius
    vec4 color;       // rgb = Color * Intensity, w = Light Type (0 = Point, 1 = Spot)
    vec4 directionWS; // xyz = Spot Direction, w = Spot Cutoff Inner Angle (Cos)
    vec4 spotParams;  // x = Spot Cutoff Outer Angle (Cos), y = Shadow Map Index (-1 if none), zw = Padding
};

// Set 0 Bindings
layout(set = 0, binding = 0) uniform sampler2D u_RT0;
layout(set = 0, binding = 1) uniform sampler2D u_RT1;
layout(set = 0, binding = 2) uniform sampler2D u_RT2;
layout(set = 0, binding = 3) uniform sampler2D u_DepthMap;
layout(set = 0, binding = 4) uniform sampler2DShadow u_ShadowMap; // COMBINED_IMAGE_SAMPLER at Binding 4

layout(std430, set = 0, binding = 5) readonly buffer LightBuffer {
    uint lightCount;
    uint pad0, pad1, pad2;
    LightData lights[];
} u_LightBuffer;

layout(set = 0, binding = 6) uniform MaterialLutBuffer {
    vec4 specularLut[256];
} u_MaterialLut;

// 128-byte compliant push constant block
layout(push_constant) uniform LightingPushConstants {
    mat4 invViewProj;       // 64 Bytes
    mat4 lightSpaceMatrix;  // 64 Bytes
} PC;

// Extended global lighting params passed via dynamic UBO or packed push constants
// (If passing SH probes via UBO, replace or map shCoeffs array here)
layout(set = 0, binding = 4) uniform LightingParams {
    vec4 cameraPos;
    vec4 sunDirection;
    vec4 sunColor;
    vec4 shCoeffs[9];
} u_Globals;

vec3 ReconstructWorldPos(vec2 uv, float depth) {
    vec4 ndc = vec4(uv * 2.0 - 1.0, depth, 1.0);
    vec4 worldPos = PC.invViewProj * ndc;
    return worldPos.xyz / worldPos.w;
}

vec3 EvaluateSHIrradiance(vec3 N) {
    const float Y00  = 0.282095;
    const float Y1m1 = 0.488603 * N.y;
    const float Y10  = 0.488603 * N.z;
    const float Y11  = 0.488603 * N.x;
    const float Y2m2 = 1.092548 * N.x * N.y;
    const float Y2m1 = 1.092548 * N.y * N.z;
    const float Y20  = 0.315392 * (3.0 * N.z * N.z - 1.0);
    const float Y21  = 1.092548 * N.x * N.z;
    const float Y22  = 0.546274 * (N.x * N.x - N.y * N.y);

    return max(
        u_Globals.shCoeffs[0].rgb * Y00  + u_Globals.shCoeffs[1].rgb * Y1m1 +
        u_Globals.shCoeffs[2].rgb * Y10  + u_Globals.shCoeffs[3].rgb * Y11  +
        u_Globals.shCoeffs[4].rgb * Y2m2 + u_Globals.shCoeffs[5].rgb * Y2m1 +
        u_Globals.shCoeffs[6].rgb * Y20  + u_Globals.shCoeffs[7].rgb * Y21  +
        u_Globals.shCoeffs[8].rgb * Y22,
        vec3(0.0)
    );
}

float CalculateShadowFactor(vec3 worldPos, vec3 N, vec3 L) {
    vec4 lightSpacePos = PC.lightSpaceMatrix * vec4(worldPos, 1.0);
    vec3 projCoords = lightSpacePos.xyz / lightSpacePos.w;
    
    // FIX 1: Vulkan Y-flip correction for texture coordinates
    projCoords.x = projCoords.x * 0.5 + 0.5;
    projCoords.y = projCoords.y * -0.5 + 0.5; 

    if (projCoords.z > 1.0 || projCoords.z < 0.0 || projCoords.x < 0.0 || projCoords.x > 1.0 || projCoords.y < 0.0 || projCoords.y > 1.0) {
        return 1.0;
    }

    float bias = max(0.005 * (1.0 - dot(N, L)), 0.0005);
    float currentDepth = projCoords.z - bias;

    float shadow = 0.0;
    vec2 texelSize = 1.0 / textureSize(u_ShadowMap, 0);

    for (int x = -1; x <= 1; ++x) {
        for (int y = -1; y <= 1; ++y) {
            vec3 sampleUv = vec3(projCoords.xy + vec2(x, y) * texelSize, currentDepth);
            shadow += texture(u_ShadowMap, sampleUv);
        }
    }
    return shadow / 9.0;
}

void main() {
    ivec2 pixelCoord = ivec2(gl_FragCoord.xy);

    vec4 albedoData   = texelFetch(u_RT0, pixelCoord, 0);
    vec4 normalData   = texelFetch(u_RT1, pixelCoord, 0);
    vec4 materialData = texelFetch(u_RT2, pixelCoord, 0);
    float depth       = texelFetch(u_DepthMap, pixelCoord, 0).r;

    if (depth >= 1.0) {
        out_Color = vec4(albedoData.rgb, 1.0);
        return;
    }

    vec3 albedo             = albedoData.rgb;
    vec3 N                  = normalize(normalData.rgb * 2.0 - 1.0);
    float roughness         = materialData.r;
    uint materialId         = uint(materialData.g * 255.0); // Extract Material ID
    float specularIntensity = materialData.b;

    // Optional: Fetch per-material specular color multiplier from LUT (Binding 6)
    vec3 materialSpecularColor = u_MaterialLut.specularLut[materialId].rgb;

    vec3 worldPos = ReconstructWorldPos(inUV, depth);
    vec3 V        = normalize(u_Globals.cameraPos.xyz - worldPos);

    // 1. Directional Sun + SH Ambient Base
    vec3 SunL          = normalize(u_Globals.sunDirection.xyz);
    vec3 SunH          = normalize(SunL + V);
    float sunShadow    = CalculateShadowFactor(worldPos, N, SunL);
    float sunNdotL     = max(dot(N, SunL), 0.0);
    vec3 directSun     = albedo * u_Globals.sunColor.rgb * u_Globals.sunColor.a * sunNdotL;
    
    float shininess    = mix(128.0, 2.0, roughness);
    float sunSpec      = pow(max(dot(N, SunH), 0.0), shininess) * sunNdotL;
    vec3 specularSun   = u_Globals.sunColor.rgb * u_Globals.sunColor.a * sunSpec * specularIntensity * materialSpecularColor;

    vec3 accumulatedLighting = albedo * EvaluateSHIrradiance(N) + (directSun + specularSun) * sunShadow;

    // 2. Dynamic Array Lights Loop
    uint numLights = min(u_LightBuffer.lightCount, 256);
    for (uint i = 0u; i < numLights; ++i) {
        LightData light = u_LightBuffer.lights[i];

        vec3 lightVec = light.positionWS.xyz - worldPos;
        float dist    = length(lightVec);
        float radius  = light.positionWS.w;

        if (dist >= radius) continue; // Early distance attenuation cull

        vec3 L = lightVec / dist;
        vec3 H = normalize(L + V);

        // Inverse-Square Distance Falloff with smooth windowing
        float atten = max(0.0, 1.0 - (dist / radius));
        atten *= atten;

        // Spot Light Cone Angle Attenuation
        if (light.color.w == 1.0) {
            float cosTheta = dot(-L, normalize(light.directionWS.xyz));
            float innerCos = light.directionWS.w;
            float outerCos = light.spotParams.x;
            float spotAtten = clamp((cosTheta - outerCos) / (innerCos - outerCos), 0.0, 1.0);
            atten *= spotAtten * spotAtten;
        }

        if (atten <= 0.0) continue;

        // Diffuse + Specular Calculation
        float NdotL = max(dot(N, L), 0.0);
        vec3 diffuse = albedo * light.color.rgb * NdotL;

        float NdotH = max(dot(N, H), 0.0);
        vec3 specular = light.color.rgb * pow(NdotH, shininess) * NdotL * specularIntensity * materialSpecularColor;

        accumulatedLighting += (diffuse + specular) * atten;
    }

    out_Color = vec4(accumulatedLighting, 1.0);
}