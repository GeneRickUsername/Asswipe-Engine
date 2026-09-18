#version 450

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

// --- Data Structures ---
// Alignment follows std430 rules: 
// vec3 (12 bytes) + float (4 bytes) = 16-byte boundary padding
struct TectonicPoint {
    vec3 position;    // Unit sphere position
    float baseHeight; // Local crustal thickness offset
    vec3 velocity;    // Surface motion vector
    float crustType;  // 0.0 = Oceanic, 1.0 = Continental
};

// --- Storage Buffer (Binding 0) ---
layout(std430, set = 0, binding = 0) readonly buffer TectonicBuffer {
    TectonicPoint u_TectonicPoints[];
};

// --- Storage Image Output (Binding 1) ---
// R: Height, G: Temperature, B: Humidity, A: Plate ID
layout(set = 0, binding = 1, rgba16f) writeonly uniform image2D u_OutRawHeightMap;

// --- Push Constants ---
layout(push_constant) uniform ComputePushConstants {
    uint width;
    uint height;
    float waterLevelRatio;
    uint numTectonicPoints;
} u_Params;

void main() {
    ivec2 pixelCoord = ivec2(gl_GlobalInvocationID.xy);
    if (pixelCoord.x >= u_Params.width || pixelCoord.y >= u_Params.height) {
        return;
    }

    // 1. UV to Spherical Direction
    vec2 uv = vec2(pixelCoord) / vec2(u_Params.width, u_Params.height);
    float theta = uv.x * 6.28318530718 - 3.14159265359;
    float phi = uv.y * 3.14159265359 - 1.57079632679;

    vec3 spherePos = vec3(
        cos(phi) * cos(theta),
        sin(phi),
        cos(phi) * sin(theta)
    );

    // 2. Find 2 Closest Tectonic Plates (Voronoi)
    float minDist1 = 1e10;
    float minDist2 = 1e10;
    uint idx1 = 0u;
    uint idx2 = 0u;

    for (uint i = 0u; i < u_Params.numTectonicPoints; i++) {
        float dist = distance(spherePos, u_TectonicPoints[i].position);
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

    TectonicPoint plate1 = u_TectonicPoints[idx1];
    TectonicPoint plate2 = u_TectonicPoints[idx2];

    // 3. Normalize Crust Elevations against Water Level
    float baseSeaLevel = u_Params.waterLevelRatio;
    float crustElevation = mix(
        baseSeaLevel * 0.5,                                 // Oceanic baseline
        baseSeaLevel + (1.0 - baseSeaLevel) * 0.4,          // Continental baseline
        plate1.crustType
    ) + plate1.baseHeight;

    // 4. Calculate Boundary Mechanics & Relative Velocity
    float boundaryDist = minDist2 - minDist1;               // Distance to Voronoi edge
    float boundaryMask = smoothstep(0.15, 0.0, boundaryDist); // 1.0 right at boundary

    if (boundaryMask > 0.0) {
        // Vector pointing from Plate 1 toward Plate 2 boundary
        vec3 boundaryDir = normalize(plate2.position - plate1.position);
        
        // Relative velocity vector across the boundary
        vec3 relVelocity = plate1.velocity - plate2.velocity;
        float convergence = dot(relVelocity, boundaryDir); // >0 converging, <0 diverging

        // A. CONVERGENT BOUNDARY
        if (convergence > 0.0) {
            if (plate1.crustType > 0.5 && plate2.crustType < 0.5) {
                // Subduction: Volcanic arc
                float volcanicArcMask = sin(clamp(boundaryDist / 0.15, 0.0, 1.0) * 3.14159265);
                float volcanicElevation = convergence * 0.35 * volcanicArcMask;
                crustElevation += volcanicElevation;
            } 
            else if (plate1.crustType > 0.5 && plate2.crustType > 0.5) {
                // Continental Collision
                float mountainUplift = convergence * 0.45 * boundaryMask;
                crustElevation += mountainUplift;
            } 
            else {
                // Oceanic Trench
                float trenchDepression = convergence * 0.2 * boundaryMask;
                crustElevation -= trenchDepression;
            }
        } 
        // B. DIVERGENT BOUNDARY
        else {
            float divergence = abs(convergence);
            if (plate1.crustType < 0.5 && plate2.crustType < 0.5) {
                // Mid-Ocean Ridge
                float ridgeExtrusion = divergence * 0.15 * boundaryMask;
                crustElevation += ridgeExtrusion;
            } 
            else {
                // Continental Rift Valley
                float riftValley = divergence * 0.25 * boundaryMask;
                crustElevation -= riftValley;
            }
        }
    }

    // 5. Calculate Temperature & Humidity Baselines
    float latitude = abs(phi) / 1.57079632679;
    float temperature = clamp(1.0 - latitude - (crustElevation * 0.3), 0.0, 1.0);
    float humidity = clamp(sin(latitude * 3.14159) * (1.0 - abs(crustElevation - baseSeaLevel)), 0.0, 1.0);

    // 6. Write Output
    imageStore(u_OutRawHeightMap, pixelCoord, vec4(crustElevation, temperature, humidity, float(idx1)));
}