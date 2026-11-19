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

const int MAX_CANDIDATES = 8;
const float PI = 3.14159265359;

float quinticSmoothstep(float edge0, float edge1, float x) {
    float t = clamp((x - edge0) / max(edge1 - edge0, 1e-6), 0.0, 1.0);
    return t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
}

vec3 hash33(vec3 p) {
    p = vec3(
        dot(p, vec3(127.1, 311.7, 74.7)),
        dot(p, vec3(269.5, 183.3, 246.1)),
        dot(p, vec3(113.5, 271.9, 124.6))
    );
    return fract(sin(p) * 43758.5453123) * 2.0 - 1.0;
}

float valueNoise3D(vec3 x) {
    vec3 i = floor(x);
    vec3 f = fract(x);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);

    float n000 = dot(hash33(i + vec3(0.0, 0.0, 0.0)), f - vec3(0.0, 0.0, 0.0));
    float n100 = dot(hash33(i + vec3(1.0, 0.0, 0.0)), f - vec3(1.0, 0.0, 0.0));
    float n010 = dot(hash33(i + vec3(0.0, 1.0, 0.0)), f - vec3(0.0, 1.0, 0.0));
    float n110 = dot(hash33(i + vec3(1.0, 1.0, 0.0)), f - vec3(1.0, 1.0, 0.0));
    float n001 = dot(hash33(i + vec3(0.0, 0.0, 1.0)), f - vec3(0.0, 0.0, 1.0));
    float n101 = dot(hash33(i + vec3(1.0, 0.0, 1.0)), f - vec3(1.0, 0.0, 1.0));
    float n011 = dot(hash33(i + vec3(0.0, 1.0, 1.0)), f - vec3(0.0, 1.0, 1.0));
    float n111 = dot(hash33(i + vec3(1.0, 1.0, 1.0)), f - vec3(1.0, 1.0, 1.0));

    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);

    float nxy0 = mix(nx00, nx10, u.y);
    float nxy1 = mix(nx01, nx11, u.y);

    return mix(nxy0, nxy1, u.z) * 0.5 + 0.5;
}

vec3 warpSpherePoint(vec3 p, float freq, float amp) {
    vec3 g = vec3(
        valueNoise3D(p * freq + vec3(11.3, 0.0, 0.0)) - 0.5,
        valueNoise3D(p * freq + vec3(0.0, 27.1, 0.0)) - 0.5,
        valueNoise3D(p * freq + vec3(0.0, 0.0, 43.7)) - 0.5
    );
    vec3 tangentWarp = g - dot(g, p) * p;
    return normalize(p + tangentWarp * amp);
}

float sphericalDist(vec3 a, vec3 b) {
    return acos(clamp(dot(normalize(a), normalize(b)), -1.0, 1.0));
}

float estimateEdgeDistance(vec3 P, vec3 A, vec3 B) {
    vec3 crossAB = cross(A, B);
    float lenCross = length(crossAB);
    if (lenCross < 1e-6) return 1e5;

    vec3 n = crossAB / lenCross;
    vec3 sumAB = A + B;
    float lenSum = length(sumAB);
    if (lenSum < 1e-6) return 1e5;

    vec3 M = sumAB / lenSum;
    vec3 P_proj = P - dot(P, n) * n;
    float lenProj = length(P_proj);
    if (lenProj < 1e-6) return 0.0;

    float sinAngle = clamp(length(cross(M, P_proj)) / lenProj, 0.0, 1.0);
    return asin(sinAngle);
}

vec3 computeCornerCandidate(vec3 A, vec3 B, vec3 C) {
    vec3 dir = cross(B - A, C - A);
    float lenDir = length(dir);
    if (lenDir < 1e-6) return normalize(A);

    vec3 q = dir / lenDir;
    vec3 centroidDir = normalize(A + B + C);
    if (dot(q, centroidDir) < 0.0) {
        q = -q;
    }
    return q;
}

bool isCloserToAnyOtherCandidate(vec3 testPos, uint targetIdx, uint candCount, uint candIdx[MAX_CANDIDATES]) {
    float targetDistSq = dot(testPos - normalize(u_PlateCells[targetIdx].position), testPos - normalize(u_PlateCells[targetIdx].position));
    for (uint m = 0u; m < candCount; m++) {
        uint idx = candIdx[m];
        if (idx == targetIdx) continue;
        vec3 posM = normalize(u_PlateCells[idx].position);
        float dSq = dot(testPos - posM, testPos - posM);
        if (dSq < targetDistSq - 1e-6) {
            return true;
        }
    }
    return false;
}

vec3 perlinGrad3(ivec3 cell, int plateSeed) {
    // Deterministic hash seeded by both lattice cell and tectonic plate ID
    vec3 p = vec3(cell) + vec3(float(plateSeed) * 37.17, float(plateSeed) * 91.53, float(plateSeed) * 53.81);
    float h0 = fract(sin(dot(p, vec3(127.1, 311.7, 74.7))) * 43758.5453123);
    float h1 = fract(sin(dot(p, vec3(269.5, 183.3, 246.1))) * 43758.5453123);
    float h2 = fract(sin(dot(p, vec3(113.5, 271.9, 124.6))) * 43758.5453123);

    // Uniform-ish direction on unit sphere via spherical coordinates
    float z = h0 * 2.0 - 1.0;
    float r = sqrt(max(0.0, 1.0 - z * z));
    float angle = h1 * 2.0 * PI;
    return vec3(r * cos(angle), r * sin(angle), z) * mix(0.85, 1.15, h2);
}

// Returns Perlin noise roughly in [-1, 1]
float perlin3D(vec3 x, int plateId) {
    ivec3 i = ivec3(floor(x));
    vec3 f = fract(x);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);

    float n000 = dot(perlinGrad3(i + ivec3(0, 0, 0), plateId), f - vec3(0.0, 0.0, 0.0));
    float n100 = dot(perlinGrad3(i + ivec3(1, 0, 0), plateId), f - vec3(1.0, 0.0, 0.0));
    float n010 = dot(perlinGrad3(i + ivec3(0, 1, 0), plateId), f - vec3(0.0, 1.0, 0.0));
    float n110 = dot(perlinGrad3(i + ivec3(1, 1, 0), plateId), f - vec3(1.0, 1.0, 0.0));
    float n001 = dot(perlinGrad3(i + ivec3(0, 0, 1), plateId), f - vec3(0.0, 0.0, 1.0));
    float n101 = dot(perlinGrad3(i + ivec3(1, 0, 1), plateId), f - vec3(1.0, 0.0, 1.0));
    float n011 = dot(perlinGrad3(i + ivec3(0, 1, 1), plateId), f - vec3(0.0, 1.0, 1.0));
    float n111 = dot(perlinGrad3(i + ivec3(1, 1, 1), plateId), f - vec3(1.0, 1.0, 1.0));

    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);

    float nxy0 = mix(nx00, nx10, u.y);
    float nxy1 = mix(nx01, nx11, u.y);

    // Scale to approximately [-1, 1]
    return mix(nxy0, nxy1, u.z) * 1.35;
}

void main() {
    ivec2 pixelCoord = ivec2(gl_GlobalInvocationID.xy);
    if (pixelCoord.x >= u_Params.width || pixelCoord.y >= u_Params.height || u_Params.numCells == 0u) {
        return;
    }

    // 1. UV -> unit sphere direction -> domain-warped sample point P
    vec2 uv = vec2(pixelCoord) / vec2(u_Params.width, u_Params.height);
    float theta = uv.x * 2.0 * PI - PI;
    float phi = uv.y * PI - 0.5 * PI;

    vec3 spherePos = normalize(vec3(
        cos(phi) * cos(theta),
        sin(phi),
        cos(phi) * sin(theta)
    ));

    // Break up Voronoi edges smoothly via tangent-space warp on P
    vec3 P = warpSpherePoint(spherePos, 7.0, 0.08);

    // 2. Find top MAX_CANDIDATES closest cells using squared Cartesian distance
    uint candCount = min(u_Params.numCells, uint(MAX_CANDIDATES));
    float candDistSq[MAX_CANDIDATES];
    uint candIdx[MAX_CANDIDATES];

    for (uint k = 0u; k < uint(MAX_CANDIDATES); k++) {
        candDistSq[k] = 1e20;
        candIdx[k] = 0u;
    }

    for (uint i = 0u; i < u_Params.numCells; i++) {
        vec3 cellPos = normalize(u_PlateCells[i].position);
        vec3 diff = cellPos - P;
        float dSq = dot(diff, diff);

        if (dSq < candDistSq[candCount - 1u]) {
            candDistSq[candCount - 1u] = dSq;
            candIdx[candCount - 1u] = i;

            for (uint j = candCount - 1u; j > 0u; j--) {
                if (candDistSq[j] < candDistSq[j - 1u]) {
                    float td = candDistSq[j - 1u];
                    candDistSq[j - 1u] = candDistSq[j];
                    candDistSq[j] = td;

                    uint ti = candIdx[j - 1u];
                    candIdx[j - 1u] = candIdx[j];
                    candIdx[j] = ti;
                }
            }
        }
    }

    uint ownerIdx = candIdx[0];
    PlateCell cellA = u_PlateCells[ownerIdx];
    vec3 A = normalize(cellA.position);

    // 3. Collect valid spherical corner distances for neighboring candidate cells
    float neighborCornerDist[MAX_CANDIDATES];
    for (uint k = 0u; k < uint(MAX_CANDIDATES); k++) {
        neighborCornerDist[k] = 1e10;
    }

    for (uint i = 1u; i < candCount; i++) {
        for (uint j = i + 1u; j < candCount; j++) {
            uint idxB = candIdx[i];
            uint idxC = candIdx[j];
            vec3 B = normalize(u_PlateCells[idxB].position);
            vec3 C = normalize(u_PlateCells[idxC].position);

            vec3 Q = computeCornerCandidate(A, B, C);
            // Discard corner if any candidate in our neighborhood is closer to Q than A is
            if (!isCloserToAnyOtherCandidate(Q, ownerIdx, candCount, candIdx)) {
                float dCorner = sphericalDist(P, Q);
                if (dCorner < neighborCornerDist[i]) neighborCornerDist[i] = dCorner;
                if (dCorner < neighborCornerDist[j]) neighborCornerDist[j] = dCorner;
            }
        }
    }

    // 4. Compute boundary distances & quintic smoothstep blend weights across neighbors
    float blendWidth = 0.09; // Transition half-width b in radians
    float weights[MAX_CANDIDATES];
    float boundaryDists[MAX_CANDIDATES];
    bool hasNeighbor[MAX_CANDIDATES];
    uint zeroDistCount = 0u;

    weights[0] = 1.0; // Owner starts with relative weight 1.0
    boundaryDists[0] = 1e10;
    hasNeighbor[0] = false;

    float weightSum = weights[0];

    for (uint k = 1u; k < candCount; k++) {
        uint idxB = candIdx[k];
        PlateCell cellB = u_PlateCells[idxB];
        vec3 B = normalize(cellB.position);

        vec3 crossAB = cross(A, B);
        float lenCross = length(crossAB);
        float lenSum = length(A + B);

        if (lenCross < 1e-6 || lenSum < 1e-6) {
            weights[k] = 0.0;
            boundaryDists[k] = 1e10;
            hasNeighbor[k] = false;
            continue;
        }

        vec3 n = crossAB / lenCross;
        vec3 M = (A + B) / lenSum;

        // Test whether another candidate blocks this segment of the A-B bisector
        vec3 perpComponent = dot(P, n) * n;
        vec3 testPoint = normalize(M + perpComponent);
        bool edgeBlocked = isCloserToAnyOtherCandidate(testPoint, idxB, candCount, candIdx);

        float dEdge = estimateEdgeDistance(P, A, B);
        float effectiveDist = dEdge;

        if (edgeBlocked) {
            // If the direct edge is blocked, fall back to valid corner distance (or push out if none)
            effectiveDist = neighborCornerDist[k];
        } else if (neighborCornerDist[k] < 1e9) {
            // Account for valid corner proximity when near a cell vertex
            effectiveDist = min(dEdge, neighborCornerDist[k]);
        }

        boundaryDists[k] = effectiveDist;
        hasNeighbor[k] = true;

        if (effectiveDist <= 1e-5) {
            zeroDistCount++;
        }

        // Quintic smoothstep s = S(1/2 + d / (2b))
        float s = quinticSmoothstep(-blendWidth, blendWidth, effectiveDist);
        float w = (1.0 - s) / max(s, 1e-5);
        weights[k] = w;
        weightSum += w;
    }

    // If multiple sites tie at zero distance, give equal weights to tied candidates
    float smoothBase = 0.0;
    if (zeroDistCount > 0u) {
        float equalW = 1.0 / float(zeroDistCount + 1u);
        smoothBase += cellA.baseHeight * equalW;
        for (uint k = 1u; k < candCount; k++) {
            if (hasNeighbor[k] && boundaryDists[k] <= 1e-5) {
                smoothBase += u_PlateCells[candIdx[k]].baseHeight * equalW;
            }
        }
    } else {
        float invTotal = 1.0 / max(weightSum, 1e-6);
        smoothBase += cellA.baseHeight * (weights[0] * invTotal);
        for (uint k = 1u; k < candCount; k++) {
            if (hasNeighbor[k]) {
                smoothBase += u_PlateCells[candIdx[k]].baseHeight * (weights[k] * invTotal);
            }
        }
    }

    // 5. Tectonic fault deformation along active plate boundaries
    float baseSeaLevel = u_Params.waterLevelRatio;
    float dynamicCrustType = smoothstep(baseSeaLevel - 0.05, baseSeaLevel + 0.05, smoothBase);
    float crustElevation = smoothBase;
    float deformationSum = 0.0;
    float faultHalfWidth = 0.12;

    for (uint k = 1u; k < candCount; k++) {
        if (!hasNeighbor[k]) continue;

        uint idxA = ownerIdx;
        uint idxB = candIdx[k];

        if (idxA > idxB) {
            uint temp = idxA;
            idxA = idxB;
            idxB = temp;
        }

        PlateCell pCellA = u_PlateCells[idxA];
        PlateCell pCellB = u_PlateCells[idxB];

        if (pCellA.plateId != pCellB.plateId) {
            float distToBoundary = boundaryDists[k];
            float faultMask = smoothstep(faultHalfWidth, 0.0, distToBoundary);

            if (faultMask > 0.0) {
                vec3 posA = normalize(pCellA.position);
                vec3 posB = normalize(pCellB.position);
                vec3 cellVector = posB - posA;
                float dist12 = length(cellVector);
                if (dist12 < 1e-5) continue;

                vec3 boundaryDir = cellVector / dist12;
                vec3 relVel = pCellA.velocity - pCellB.velocity;
                float convergence = dot(relVel, boundaryDir);

                float neighborInfluence = clamp(weights[k] / max(weightSum, 1e-6), 0.0, 1.0);
                float maskWeight = faultMask * (0.25 + neighborInfluence);

                if (convergence > 0.0) {
                    float continentalFactor = smoothstep(0.3, 0.7, dynamicCrustType);
                    float uplift = convergence * 0.50 * continentalFactor;
                    float arcProfile = sin(faultMask * PI);
                    float trench = -(convergence * 0.35 * arcProfile + (1.0 - dynamicCrustType) * 0.15) * (1.0 - continentalFactor);
                    deformationSum += (uplift + trench) * maskWeight;
                } else {
                    float divergence = abs(convergence);
                    float ridgeFactor = 1.0 - smoothstep(0.3, 0.7, dynamicCrustType);
                    float ridge = divergence * 0.30 * ridgeFactor;
                    float rift = -divergence * 0.40 * (1.0 - ridgeFactor);
                    deformationSum += (ridge + rift) * maskWeight;
                }
            }
        }
    }

    crustElevation += deformationSum;

    // 5.5 PER-PLATE PERLIN NOISE (subtle elevation variation unique to each plateId)
    float noiseFreq = 6.0;      // Spatial frequency on the unit sphere
    float noiseAmplitude = 0.06; // Subtle height contribution

    float plateNoise = 0.0;
    if (zeroDistCount > 0u) {
        float equalW = 1.0 / float(zeroDistCount + 1u);
        plateNoise += perlin3D(spherePos * noiseFreq, cellA.plateId) * equalW;
        for (uint k = 1u; k < candCount; k++) {
            if (hasNeighbor[k] && boundaryDists[k] <= 1e-5) {
                plateNoise += perlin3D(spherePos * noiseFreq, u_PlateCells[candIdx[k]].plateId) * equalW;
            }
        }
    } else {
        float invTotal = 1.0 / max(weightSum, 1e-6);
        plateNoise += perlin3D(spherePos * noiseFreq, cellA.plateId) * (weights[0] * invTotal);
        for (uint k = 1u; k < candCount; k++) {
            if (hasNeighbor[k]) {
                plateNoise += perlin3D(spherePos * noiseFreq, u_PlateCells[candIdx[k]].plateId) * (weights[k] * invTotal);
            }
        }
    }

    plateNoise += -0.5;

    crustElevation += plateNoise * noiseAmplitude;

    // 6. Store heightmap + normalized plate ID
    float plateNorm = u_Params.numPlates > 0u
        ? float(cellA.plateId) / float(u_Params.numPlates)
        : 0.0;

    imageStore(u_OutRawHeightMap, pixelCoord, vec4(crustElevation, 0.0, 0.0, plateNorm));
}