#version 450

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

struct PlateCell {
    vec3 position;
    float _pad0;      // Pad to 16-byte boundary
    vec3 velocity;
    float baseHeight;
    int plateId;
    float boundaryDist;
    vec2 _pad1;       // Pad total struct size to 48 bytes
};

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

const int K = 3;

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

    // 2. Find K Closest Plate Cells (Arc Distances with Organic Jitter)
    float kDists[K];
    uint kIndices[K];

    for (int k = 0; k < K; k++) {
        kDists[k] = 1e10;
        kIndices[k] = 0u;
    }

    for (uint i = 0u; i < u_Params.numCells; i++) {
        PlateCell cell = u_PlateCells[i];

        // --- ORGANIC BORDER JITTER ---
        // Generate a deterministic pseudo-random offset vector using the cell index as a seed
        vec3 seed3 = vec3(float(i) * 12.9898, float(i) * 78.233, float(i) * 45.164);
        float rx = fract(sin(dot(seed3, vec3(12.9898, 78.233, 45.164))) * 43758.5453) - 0.5;
        float ry = fract(cos(dot(seed3, vec3(93.9898, 67.233, 21.164))) * 43758.5453) - 0.5;
        float rz = fract(sin(dot(seed3, vec3(41.9898, 12.233, 89.164))) * 43758.5453) - 0.5;
        
        vec3 jitterDir = normalize(vec3(rx, ry, rz));
        // Project jitter onto the tangent plane of the sphere so it stays on the surface
        jitterDir = normalize(jitterDir - dot(jitterDir, cell.position) * cell.position);
        
        // Jitter amplitude (adjust 0.06 to make borders more or less warped/jagged)
        float jitterAmount = 0.06; 
        vec3 effectiveCellPos = normalize(cell.position + jitterDir * jitterAmount);
        // -----------------------------

        float cosAngle = clamp(dot(spherePos, effectiveCellPos), -1.0, 1.0);
        float dist = acos(cosAngle);

        if (dist < kDists[K - 1]) {
            kDists[K - 1] = dist;
            kIndices[K - 1] = i;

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

    // 3. BASELINE BLENDING (Continuous terrain interpolation across cell borders)
    float kWeights[K];
    float totalWeight = 0.0;
    for (int k = 0; k < K; k++) {
        // IDW weighting curve for smooth continental transition
        kWeights[k] = 1.0 / (pow(kDists[k], 2.5) + 0.0001);
        totalWeight += kWeights[k];
    }

    float smoothBase = 0.0;
    for (int k = 0; k < K; k++) {
        kWeights[k] /= totalWeight; // Normalize
        smoothBase += u_PlateCells[kIndices[k]].baseHeight * kWeights[k];
    }

    float baseSeaLevel = u_Params.waterLevelRatio;
    float dynamicCrustType = smoothstep(baseSeaLevel - 0.05, baseSeaLevel + 0.05, smoothBase);
    float crustElevation = smoothBase;

    // 4. STRUCTURAL FAULT LINE DEFORMATION (Additions / Subtractions)
    float deformationSum = 0.0;
    
    // Control width of mountain ranges and trenches along fault line (e.g. 0.12 radians arc dist)
    float faultHalfWidth = 0.12; 

    for (int i = 0; i < K - 1; i++) {
        for (int j = i + 1; j < K; j++) {
            uint idxA = kIndices[i];
            uint idxB = kIndices[j];

            // Deterministic ordering prevents sign flipping across cell boundaries
            if (idxA > idxB) {
                uint temp = idxA;
                idxA = idxB;
                idxB = temp;
            }

            PlateCell cellA = u_PlateCells[idxA];
            PlateCell cellB = u_PlateCells[idxB];

            if (cellA.plateId != cellB.plateId) {
                vec3 cellVector = cellB.position - cellA.position;
                float dist12 = length(cellVector);
                if (dist12 < 0.0001) continue;

                vec3 boundaryDir = cellVector / dist12;

                // Perpendicular distance to the midplane fault line separating cellA and cellB
                vec3 midPoint = (cellA.position + cellB.position) * 0.5;
                float distFromFault = abs(dot(spherePos - midPoint, boundaryDir));

                // Localized fault mask: 1.0 directly on the seam, zero past faultHalfWidth
                float faultMask = smoothstep(faultHalfWidth, 0.0, distFromFault);

                if (faultMask > 0.0) {
                    // Combine fault mask with pair participation weight to prevent seams at 3-way corners
                    float blendWeight = faultMask * (kWeights[i] + kWeights[j]);

                    vec3 relVel = cellA.velocity - cellB.velocity;
                    float convergence = dot(relVel, boundaryDir);

                    if (convergence > 0.0) {
                        // CONVERGENT: ADDITION (Uplift) or SUBTRACTION (Trench)
                        float continentalFactor = smoothstep(0.3, 0.7, dynamicCrustType);

                        // Orogeny mountain uplift (Additive)
                        float uplift = convergence * 0.50 * continentalFactor;

                        // Subduction ocean trench (Subtractive)
                        float arcProfile = sin(faultMask * 3.14159265);
                        float trench = -(convergence * 0.35 * arcProfile + (1.0 - dynamicCrustType) * 0.15) * (1.0 - continentalFactor);

                        deformationSum += (uplift + trench) * blendWeight;
                    } else {
                        // DIVERGENT: ADDITION (Mid-Ocean Ridge) or SUBTRACTION (Rift Valley)
                        float divergence = abs(convergence);
                        float ridgeFactor = 1.0 - smoothstep(0.3, 0.7, dynamicCrustType);

                        // Oceanic spreading ridge (Additive)
                        float ridge = divergence * 0.30 * ridgeFactor;

                        // Continental rift valley (Subtractive)
                        float rift = -divergence * 0.40 * (1.0 - ridgeFactor);

                        deformationSum += (ridge + rift) * blendWeight;
                    }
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
    imageStore(u_OutRawHeightMap, pixelCoord, vec4(crustElevation, temperature, humidity, float(u_PlateCells[kIndices[0]].plateId) / float(u_Params.numPlates)));
}