#version 450

layout(location = 0) in vec3 inPosition; // Base grid vertex in local range [0, 1]

struct TerrainInstanceData {
    vec2 nodePosition;
    float nodeSize;
    uint faceIndex;
    float planetRadius;
    float maxElevation;
    uint biomeBufferOffset;
    uint biomeCount;
    vec4 planetCenter; // w: sea level as a share of the height range
};

layout(std140, set = 0, binding = 1) readonly buffer TerrainInstanceBuffer {
    TerrainInstanceData instances[];
} terrainInstances;

layout(set = 0, binding = 0) uniform sampler2D heightmapTexture;

layout(push_constant) uniform PushConstants {
    mat4 viewProj;
} pc;

layout(location = 0) out vec3 fragNormal;
layout(location = 1) out vec2 fragUV;
layout(location = 9) out vec3 fragPlanetPos;          // metres from the planet centre, for tiling the ground textures
layout(location = 2) out float fragHeightSample;
layout(location = 3) out float fragPrecipitation;
layout(location = 4) out float fragTemperature;
layout(location = 5) out vec3 fragSphereDir;
layout(location = 6) flat out uint fragBiomeOffset; // Pass offset
layout(location = 7) flat out uint fragBiomeCount;  // Pass count
layout(location = 8) flat out float fragSeaLevel;

void getFaceVectors(uint face, out vec3 normal, out vec3 up, out vec3 right) {
    switch(face) {
        case 0: normal = vec3(1.0, 0.0, 0.0); up = vec3(0.0, 1.0, 0.0); right = vec3(0.0, 0.0, -1.0); break;
        case 1: normal = vec3(-1.0, 0.0, 0.0); up = vec3(0.0, 1.0, 0.0); right = vec3(0.0, 0.0, 1.0); break;
        case 2: normal = vec3(0.0, 1.0, 0.0); up = vec3(0.0, 0.0, -1.0); right = vec3(1.0, 0.0, 0.0); break;
        case 3: normal = vec3(0.0, -1.0, 0.0); up = vec3(0.0, 0.0, 1.0); right = vec3(1.0, 0.0, 0.0); break;
        case 4: normal = vec3(0.0, 0.0, 1.0); up = vec3(0.0, 1.0, 0.0); right = vec3(1.0, 0.0, 0.0); break;
        case 5: normal = vec3(0.0, 0.0, -1.0); up = vec3(0.0, 1.0, 0.0); right = vec3(-1.0, 0.0, 0.0); break;
        default: normal = vec3(0.0, 1.0, 0.0); up = vec3(0.0, 0.0, 1.0); right = vec3(1.0, 0.0, 0.0); break;
    }
}

vec3 cubeToSphere(vec3 p) {
    float x2 = p.x * p.x;
    float y2 = p.y * p.y;
    float z2 = p.z * p.z;

    vec3 s;
    s.x = p.x * sqrt(max(0.0, 1.0 - (y2 * 0.5) - (z2 * 0.5) + (y2 * z2 / 3.0)));
    s.y = p.y * sqrt(max(0.0, 1.0 - (z2 * 0.5) - (x2 * 0.5) + (z2 * x2 / 3.0)));
    s.z = p.z * sqrt(max(0.0, 1.0 - (x2 * 0.5) - (y2 * 0.5) + (x2 * y2 / 3.0)));
    return s;
}

vec2 sphereToEquirectangular(vec3 dir) {
    float u = 0.5 + (atan(dir.z, dir.x) / (2.0 * 3.14159265359));
    float v = 0.5 + (asin(clamp(dir.y, -1.0, 1.0)) / 3.14159265359);
    return vec2(u, v);
}

void main() {
    TerrainInstanceData inst = terrainInstances.instances[gl_InstanceIndex];

    float halfSize = inst.nodeSize * 0.5;
    vec2 localCoord = (inst.nodePosition - vec2(halfSize)) + (inPosition.xy * inst.nodeSize);

    vec3 normal, up, right;
    getFaceVectors(inst.faceIndex, normal, up, right);

    vec3 cubePoint = normal + (right * localCoord.x) + (up * localCoord.y);
    vec3 sphereDir = cubeToSphere(cubePoint);
    vec3 unitSpherePoint = normalize(sphereDir);

    fragSphereDir = unitSpherePoint; // Pass it down to fragment shader
    vec2 uv = sphereToEquirectangular(unitSpherePoint);
    
    // (Optional) You can still sample in vertex shader for vertex displacement
    vec4 climateSample = texture(heightmapTexture, uv);
    fragHeightSample = climateSample.r;
    fragPrecipitation = climateSample.g;
    fragTemperature = climateSample.b;

    float totalRadius = max(1.0, inst.planetRadius + (fragHeightSample * inst.maxElevation) + inPosition.z);

    vec3 localWorldPos = unitSpherePoint * totalRadius;
    vec3 worldPos = localWorldPos + inst.planetCenter.xyz;
    fragPlanetPos = localWorldPos;

    fragNormal = unitSpherePoint;
    fragUV = inPosition.xy;
    fragBiomeOffset = inst.biomeBufferOffset;
    fragBiomeCount = inst.biomeCount;
    fragSeaLevel = inst.planetCenter.w;

    gl_Position = pc.viewProj * vec4(worldPos, 1.0);
}