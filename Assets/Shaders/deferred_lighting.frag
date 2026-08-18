#version 450

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 outFragColor;

// G-Buffer Input Samplers
layout(set = 0, binding = 0) uniform sampler2D gPosition;
layout(set = 0, binding = 1) uniform sampler2D gNormal;
layout(set = 0, binding = 2) uniform sampler2D gAlbedo;
layout(set = 0, binding = 3) uniform sampler2D gPBRParams;

struct PointLight {
    vec4 position;
    vec4 color; // RGB + Intensity
};

layout(std140, set = 0, binding = 4) uniform LightBuffer {
    PointLight lights[16];
    vec4 cameraPos;
    int lightCount;
};

const float PI = 3.14159265359;

// Normal Distribution Function (GGX)
float DistributionGGX(vec3 N, vec3 H, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float NdotH2 = NdotH * NdotH;
    
    float num = a2;
    float denom = (NdotH2 * (a2 - 1.0) + 1.0);
    return num / (PI * denom * denom);
}

// Geometry Function (Schlick-GGX)
float GeometrySchlickGGX(float NdotV, float roughness) {
    float r = (roughness + 1.0);
    float k = (r * r) / 8.0;
    return NdotV / (NdotV * (1.0 - k) + k);
}

float GeometrySmith(vec3 N, vec3 V, vec3 L, float roughness) {
    float NdotV = max(dot(N, V), 0.0);
    float NdotL = max(dot(N, L), 0.0);
    return GeometrySchlickGGX(NdotV, roughness) * GeometrySchlickGGX(NdotL, roughness);
}

// Fresnel Function (Schlick approximation)
vec3 fresnelSchlick(float cosTheta, vec3 F0) {
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

void main() {
    // Sample G-Buffer
    vec3 worldPos  = texture(gPosition, inUV).rgb;
    vec3 N         = texture(gNormal, inUV).rgb;
    vec3 albedo    = texture(gAlbedo, inUV).rgb;
    float roughness= texture(gPBRParams, inUV).r;
    float metallic = texture(gPBRParams, inUV).g;
    float ao       = texture(gPBRParams, inUV).b;

    vec3 V = normalize(cameraPos.xyz - worldPos);
    vec3 F0 = mix(vec3(0.04), albedo, metallic);

    vec3 Lo = vec3(0.0);

    for(int i = 0; i < lightCount; ++i) {
        // Calculate per-light radiance
        vec3 L = normalize(lights[i].position.xyz - worldPos);
        vec3 H = normalize(V + L);
        float distance = length(lights[i].position.xyz - worldPos);
        float attenuation = 1.0 / (distance * distance);
        vec3 radiance = lights[i].color.rgb * lights[i].color.w * attenuation;

        // Cook-Torrance BRDF
        float NDF = DistributionGGX(N, H, roughness);   
        float G   = GeometrySmith(N, V, L, roughness);      
        vec3 F    = fresnelSchlick(max(dot(H, V), 0.0), F0);
           
        vec3 kS = F;
        vec3 kD = (vec3(1.0) - kS) * (1.0 - metallic);     

        vec3 numerator    = NDF * G * F;
        float denominator = 4.0 * max(dot(N, V), 0.0) * max(dot(N, L), 0.0) + 0.0001;
        vec3 specular     = numerator / denominator;

        float NdotL = max(dot(N, L), 0.0);                
        Lo += (kD * albedo / PI + specular) * radiance * NdotL;
    }   

    vec3 ambient = vec3(0.03) * albedo * ao;
    vec3 color = ambient + Lo;

    outFragColor = vec4(color, 1.0);
}