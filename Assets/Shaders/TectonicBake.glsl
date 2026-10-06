#version 450

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

struct PlateCell {
    vec3 position;
    float _pad0;      // Dummy pad to force velocity to byte 16
    vec3 velocity;
    float baseHeight;
    int plateId;
    float boundaryDist;
    vec2 _pad1;       // Dummy pad to round total struct size up to 48 bytes
};

// Bindings
layout(std430, set = 0, binding = 1) readonly buffer CellBuffer {
    PlateCell u_PlateCells[];
};

layout(set = 0, binding = 2, rgba16f) writeonly uniform image2D u_OutRawHeightMap;

layout(push_constant) uniform ComputePushConstants {
    uint width;
    uint height;
    float waterLevelRatio;
    uint numPlates;
    uint numCells;
} u_Params;

void main() {
    ivec2 pixelCoord = ivec2(gl_GlobalInvocationID.xy);
    if (pixelCoord.x >= u_Params.width || pixelCoord.y >= u_Params.height) {
        return;
    }

    // 1. UV to Spherical Direction Vector
    vec2 uv = vec2(pixelCoord) / vec2(u_Params.width, u_Params.height);
    float theta = uv.x * 6.28318530718 - 3.14159265359;
    float phi = uv.y * 3.14159265359 - 1.57079632679;

    vec3 spherePos = vec3(
        cos(phi) * cos(theta),
        sin(phi),
        cos(phi) * sin(theta)
    );

    // 2. Find 2 Closest Plate Cells
    float minDist1 = 1e10;
    float minDist2 = 1e10;
    uint idx1 = 0u;
    uint idx2 = 0u;

    for (uint i = 0u; i < u_Params.numCells; i++) {
        float dist = distance(spherePos, u_PlateCells[i].position);
        if (dist < minDist1) {
            minDist2 = minDist1;
            idx2 = idx1;
            minDist1 = dist;
            idx1 = i;
        } else if (dist < minDist2) {
            minDist2 = dist;
            idx2 = i;
        }
    }

    PlateCell cell1 = u_PlateCells[idx1];
    PlateCell cell2 = u_PlateCells[idx2];

    float baseSeaLevel = u_Params.waterLevelRatio;

    // Use direct cell base height without linear blend interpolation
    float crustElevation = cell1.baseHeight;

    // Absolute threshold check: 1.0 (Continental) if above sea level, 0.0 (Oceanic) if below
    float dynamicCrustType = step(baseSeaLevel, cell1.baseHeight);

    // 3. Crisp Boundary Physics
    float cellDelta = minDist2 - minDist1;
    float boundaryWidth = 0.08; // Narrower zone for sharp boundary deformities
    
    // Linear falloff that terminates abruptly at boundaryWidth boundary
    float boundaryMask = max(0.0, 1.0 - (cellDelta / boundaryWidth));

    // 4. Climate Baselines
    float latitude = abs(phi) / 1.57079632679;
    float temperature = clamp(1.0 - latitude - (crustElevation * 0.3), 0.0, 1.0);
    float humidity = clamp(sin(latitude * 3.14159) * (1.0 - abs(crustElevation - baseSeaLevel)), 0.0, 1.0);

    // 5. Output to Storage Image
    imageStore(u_OutRawHeightMap, pixelCoord, vec4(crustElevation, temperature, humidity, float(cell1.plateId)));
}