#version 450

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

// Binding 2: Raw Heightmap input
layout(set = 0, binding = 2, rgba16f) readonly uniform image2D u_RawHeightmap;

// Binding 3: Eroded Heightmap output
layout(set = 0, binding = 3, rgba16f) writeonly uniform image2D u_ErodedHeightmap;

// --- Push Constants ---
layout(push_constant) uniform ComputePushConstants {
    uint width;
    uint height;
    float waterLevelRatio;
    uint numPlates;
    uint numCells;
} u_Params;

#define TAU 6.28318530717959

// --- Helper Functions ---

float clamp01(float x) {
    return clamp(x, 0.0, 1.0);
}

vec2 hash(vec2 p) {
    p = vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3)));
    return fract(sin(p) * 43758.5453123) * 2.0 - 1.0;
}

float pow_inv(float t, float power) {
    return 1.0 - pow(1.0 - clamp01(t), power);
}

float ease_out(float t) {
    float v = 1.0 - clamp01(t);
    return 1.0 - v * v;
}

float smooth_start(float t, float smoothing) {
    if (t >= smoothing)
        return t - 0.5 * smoothing;
    return 0.5 * t * t / smoothing;
}

vec2 safe_normalize(vec2 n) {
    float l = length(n);
    return (abs(l) > 1e-10) ? (n / l) : n;
}

// Safe texture height fetch with border clamping
float sampleHeight(ivec2 coord) {
    ivec2 clampedCoord = clamp(coord, ivec2(0), ivec2(int(u_Params.width) - 1, int(u_Params.height) - 1));
    return imageLoad(u_RawHeightmap, clampedCoord).r;
}

// --- Phacelle Noise ---

vec4 PhacelleNoise(in vec2 p, vec2 normDir, float freq, float offset, float normalization) {
    vec2 sideDir = normDir.yx * vec2(-1.0, 1.0) * freq * TAU;
    offset *= TAU;

    vec2 pInt = floor(p);
    vec2 pFrac = fract(p);
    vec2 phaseDir = vec2(0.0);
    float weightSum = 0.0;

    for (int i = -1; i <= 2; i++) {
        for (int j = -1; j <= 2; j++) {
            vec2 gridOffset = vec2(float(i), float(j));
            vec2 gridPoint = pInt + gridOffset;
            vec2 randomOffset = hash(gridPoint) * 0.5;
            vec2 vectorFromCellPoint = pFrac - gridOffset - randomOffset;

            float sqrDist = dot(vectorFromCellPoint, vectorFromCellPoint);
            float weight = exp(-sqrDist * 2.0);
            weight = max(0.0, weight - 0.01111);

            weightSum += weight;

            float waveInput = dot(vectorFromCellPoint, sideDir) + offset;
            phaseDir += vec2(cos(waveInput), sin(waveInput)) * weight;
        }
    }

    vec2 interpolated = phaseDir / max(weightSum, 1e-5);
    float magnitude = sqrt(dot(interpolated, interpolated));
    magnitude = max(1.0 - normalization, magnitude);
    return vec4(interpolated / magnitude, sideDir);
}

// --- Core Erosion Filter ---

vec4 ErosionFilter(
    in vec2 p, 
    vec3 heightAndSlope, 
    float fadeTarget,
    float strength, 
    float gullyWeight, 
    float detail, 
    vec4 rounding, 
    vec4 onset, 
    vec2 assumedSlope,
    float scale, 
    int octaves, 
    float lacunarity,
    float gain, 
    float cellScale, 
    float normalization,
    out float ridgeMap, 
    out float debug
) {
    strength *= scale;
    fadeTarget = clamp(fadeTarget, -1.0, 1.0);
    
    vec3 inputHeightAndSlope = heightAndSlope;
    float freq = 1.0 / (scale * cellScale);
    float slopeLength = max(length(heightAndSlope.yz), 1e-10);
    float magnitude = 0.0;
    float roundingMult = 1.0;
    
    float roundingForInput = mix(rounding.y, rounding.x, clamp01(fadeTarget + 0.5)) * rounding.z;
    float combiMask = ease_out(smooth_start(slopeLength * onset.x, roundingForInput * onset.x));

    float ridgeMapCombiMask = ease_out(slopeLength * onset.z);
    float ridgeMapFadeTarget = fadeTarget;
    
    vec2 gullySlope = mix(heightAndSlope.yz, heightAndSlope.yz / slopeLength * assumedSlope.x, assumedSlope.y);
    
    for (int i = 0; i < octaves; i++) {
        vec4 phacelle = PhacelleNoise(p * freq, safe_normalize(gullySlope), cellScale, 0.25, normalization);
        phacelle.zw *= -freq;
        float sloping = abs(phacelle.y);
        
        gullySlope += sign(phacelle.y) * phacelle.zw * strength * gullyWeight;
        
        vec3 gullies = vec3(phacelle.x, phacelle.y * phacelle.zw);
        vec3 fadedGullies = mix(vec3(fadeTarget, 0.0, 0.0), gullies * gullyWeight, combiMask);
        
        heightAndSlope += fadedGullies * strength;
        magnitude += strength;
        
        fadeTarget = fadedGullies.x;
        
        float roundingForOctave = mix(rounding.y, rounding.x, clamp01(phacelle.x + 0.5)) * roundingMult;
        float newMask = ease_out(smooth_start(sloping * onset.y, roundingForOctave * onset.y));
        combiMask = pow_inv(combiMask, detail) * newMask;
        
        ridgeMapFadeTarget = mix(ridgeMapFadeTarget, gullies.x, ridgeMapCombiMask);
        float newRidgeMapMask = ease_out(sloping * onset.w);
        ridgeMapCombiMask = ridgeMapCombiMask * newRidgeMapMask;

        strength *= gain;
        freq *= lacunarity;
        roundingMult *= rounding.w;
    }
    
    ridgeMap = ridgeMapFadeTarget * (1.0 - ridgeMapCombiMask);
    debug = fadeTarget;
    
    vec3 heightAndSlopeDelta = heightAndSlope - inputHeightAndSlope;
    return vec4(heightAndSlopeDelta, magnitude);
}

// --- Main Shader Execution ---

void main() {
    ivec2 pixelCoord = ivec2(gl_GlobalInvocationID.xy);
    if (pixelCoord.x >= u_Params.width || pixelCoord.y >= u_Params.height)
        return;

    vec2 uv = vec2(pixelCoord) / vec2(u_Params.width, u_Params.height);

    // 1. 3x3 Weighted Smoothing (Tent Filter) on Raw Heightmap
    float rawHeight = 
        sampleHeight(pixelCoord + ivec2(-1, -1)) * 1.0 +
        sampleHeight(pixelCoord + ivec2( 0, -1)) * 2.0 +
        sampleHeight(pixelCoord + ivec2( 1, -1)) * 1.0 +
        sampleHeight(pixelCoord + ivec2(-1,  0)) * 2.0 +
        sampleHeight(pixelCoord + ivec2( 0,  0)) * 4.0 +
        sampleHeight(pixelCoord + ivec2( 1,  0)) * 2.0 +
        sampleHeight(pixelCoord + ivec2(-1,  1)) * 1.0 +
        sampleHeight(pixelCoord + ivec2( 0,  1)) * 2.0 +
        sampleHeight(pixelCoord + ivec2( 1,  1)) * 1.0;
    rawHeight /= 16.0;

    // 2. Compute slopes from the smoothed height field
    float hRight = sampleHeight(pixelCoord + ivec2(1, 0));
    float hUp    = sampleHeight(pixelCoord + ivec2(0, 1));

    vec2 slope = vec2(hRight - rawHeight, hUp - rawHeight) * 10.0;
    vec3 heightAndSlope = vec3(rawHeight, slope);

    // 3. Default Erosion Tuning Parameters
    float scale            = 0.55;
    float strength         = 0.52;
    float gullyWeight      = 0.5;
    float detail           = 1.5;
    vec4 rounding          = vec4(0.1, 0.0, 0.1, 2.0);
    vec4 onset             = vec4(1.25, 1.25, 2.8, 1.5);
    vec2 assumedSlope      = vec2(0.7, 1.0);
    float cellScale        = 0.7;
    float normalization    = 0.5;
    int octaves            = 5;
    float lacunarity       = 2.0;
    float gain             = 0.5;
    vec2 heightOffset      = vec2(-0.05, 0.05);

    // 4. Compute Fade Target
    float fadeTarget = clamp((rawHeight - 0.5) * 2.0, -1.0, 1.0);

    // 5. Run Erosion Filter
    float ridgeMap, debugVal;
    vec4 hDelta = ErosionFilter(
        uv * 10.0,
        heightAndSlope,
        fadeTarget,
        strength,
        gullyWeight,
        detail,
        rounding,
        onset,
        assumedSlope,
        scale,
        octaves,
        lacunarity,
        gain,
        cellScale,
        normalization,
        ridgeMap,
        debugVal
    );

    // 6. Apply Height Offset to get Final Eroded Height
    float offset = mix(heightOffset.x, -fadeTarget, heightOffset.y) * hDelta.w;
    float finalErodedHeight = rawHeight + hDelta.x + offset;

    // =========================================================================
    // 7. REALISTIC CLIMATE GENERATION (TEMPERATURE & PRECIPITATION)
    // =========================================================================
    
    float phi = uv.y * 3.14159265359 - 1.57079632679;
    float latitude = abs(phi) / 1.57079632679; 

    float equatorSeaLevelTempF = 110.0; 
    float poleSeaLevelTempF = -110.0; 
    float baseTempF = mix(equatorSeaLevelTempF, poleSeaLevelTempF, pow(latitude, 1.25));

    float seaLevel = u_Params.waterLevelRatio;
    float elevationAboveSea = max(0.0, finalErodedHeight - seaLevel);
    float lapseRatePerElevationUnit = 100.0; 
    float finalTempF = baseTempF - (elevationAboveSea * lapseRatePerElevationUnit);

    finalTempF = clamp(finalTempF, -150.0, 150.0);
    float encodedTemperature = (finalTempF + 150.0) / 300.0;

    float basePrecipitation = clamp(sin(latitude * 3.14159265359 * 1.2), 0.0, 1.0);
    float orographicFactor = clamp((ridgeMap * 0.5) + (elevationAboveSea * 0.3), 0.0, 1.0);
    float precipitation = clamp(basePrecipitation * 0.6 + (orographicFactor * 0.4), 0.0, 1.0);

    // 8. Output to Storage Image
    imageStore(u_ErodedHeightmap, pixelCoord, vec4(finalErodedHeight, precipitation, encodedTemperature, ridgeMap));
}