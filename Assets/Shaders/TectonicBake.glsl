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

const int K = 4; // Track 4 nearest cells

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

    // 2. K-Nearest Neighbor Search (Insertion Sort)
    float kDists[K];
    uint kIndices[K];

    for (int k = 0; k < K; k++) {
        kDists[k] = 1e10;
        kIndices[k] = 0u;
    }

    for (uint i = 0u; i < u_Params.numCells; i++) {
        float dist = distance(spherePos, u_PlateCells[i].position);

        if (dist < kDists[K - 1]) {
            kDists[K - 1] = dist;
            kIndices[K - 1] = i;

            // Sort new distance into the top-K list
            for (int j = K - 1; j > 0; j--) {
                if (kDists[j] < kDists[j - 1]) {
                    float tempD = kDists[j - 1];
                    kDists[j - 1] = kDists[j];
                    kDists[j] = tempD;

                    uint tempI = kIndices[j - 1];
                    kIndices[j - 1] = kIndices[j];
                    kIndices[j] = tempI;
                }
            }
        }
    }

    // Closest cell defines primary ownership
    PlateCell primaryCell = u_PlateCells[kIndices[0]];

    // 3. Inverse Distance Weighting (IDW) for Base Terrain & Crust Type
    float totalWeight = 0.0;
    float smoothBase = 0.0;

    for (int k = 0; k < K; k++) {
        // Soft IDW falloff curve
        float w = 1.0 / (pow(kDists[k], 2.0) + 0.001);
        smoothBase += u_PlateCells[kIndices[k]].baseHeight * w;
        totalWeight += w;
    }
    smoothBase /= totalWeight;

    float baseSeaLevel = u_Params.waterLevelRatio;
    float dynamicCrustType = smoothstep(baseSeaLevel - 0.05, baseSeaLevel + 0.05, smoothBase);
    float crustElevation = smoothBase;

    // 4. K-Nearest Boundary Physics
    // Allows neighbor plate influences to bleed deep across primary cell boundaries
    float influenceRadius = 0.5; // Radius past cell centers (in spherical arc distance)
    float deformationSum = 0.0;

    for (int k = 1; k < K; k++) {
        PlateCell neighborCell = u_PlateCells[kIndices[k]];

        // Only calculate forces across different tectonic plates
        if (primaryCell.plateId != neighborCell.plateId) {
            float distToNeighbor = kDists[k];
            float boundaryMask = smoothstep(influenceRadius, 0.0, distToNeighbor);

            if (boundaryMask > 0.0) {
                vec3 boundaryDir = normalize(neighborCell.position - primaryCell.position);
                vec3 relVelocity = primaryCell.velocity - neighborCell.velocity;
                float convergence = dot(relVelocity, boundaryDir);

                if (convergence > 0.0) {
                    // Convergent Boundaries (Uplift vs Trench)
                    float continentalFactor = smoothstep(0.3, 0.7, dynamicCrustType);
                    float uplift = convergence * 0.45 * boundaryMask * continentalFactor;
                    float arc = sin(boundaryMask * 3.14159265);
                    float trench = (convergence * 0.35 * arc - (1.0 - dynamicCrustType) * 0.15 * boundaryMask) * (1.0 - continentalFactor);

                    deformationSum += (uplift + trench);
                } else {
                    // Divergent Boundaries (Ridge vs Rift)
                    float divergence = abs(convergence);
                    float ridgeFactor = 1.0 - smoothstep(0.3, 0.7, dynamicCrustType);
                    float ridge = divergence * 0.20 * boundaryMask * ridgeFactor;
                    float rift = -divergence * 0.30 * boundaryMask * (1.0 - ridgeFactor);

                    deformationSum += (ridge + rift);
                }
            }
        }
    }

    crustElevation += deformationSum;

    // 5. Climate Baselines
    float latitude = abs(phi) / 1.57079632679;
    float temperature = clamp(1.0 - latitude - (crustElevation * 0.3), 0.0, 1.0);
    float humidity = clamp(sin(latitude * 3.14159265) * (1.0 - abs(crustElevation - baseSeaLevel)), 0.0, 1.0);

    // 6. Output to Storage Image
    imageStore(u_OutRawHeightMap, pixelCoord, vec4(crustElevation, temperature, humidity, float(primaryCell.plateId)));
}