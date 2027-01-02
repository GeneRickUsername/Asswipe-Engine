#version 450

// Auto-baked 8x8 hemi-octahedral impostor fragment shader with 3-tap barycentric view interpolation.
layout(set = 0, binding = 1) uniform sampler2DArray u_ImpAlbedo;
layout(set = 0, binding = 2) uniform sampler2DArray u_ImpNormalDepth;

layout(push_constant) uniform ImpostorPush {
    mat4 viewProj;
    vec4 gridParams;    // x = gridSize (8), y = materialId / 255.0, z = roughness, w = alphaCutoff
    vec4 windTime;      // x = time, y = windStrength, z = sss, w = specular
    vec4 tintExtra;     // rgb = species tint, w = unused
} pc;

layout(location = 0) in vec2 v_QuadUV;
layout(location = 1) flat in vec3 v_LocalView;
layout(location = 2) flat in vec4 v_Rot;
layout(location = 3) flat in vec4 v_TintFade;
layout(location = 4) flat in vec2 v_FadeDist; // x = fadePolarity, y = dist (m)

layout(location = 0) out vec4 out_RT0;
layout(location = 1) out vec4 out_RT1;
layout(location = 2) out vec4 out_RT2;

vec3 qrot(vec4 q, vec3 v) {
    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
}

float bayer4(ivec2 p) {
    const float m[16] = float[16](
        0.0/16.0,  8.0/16.0,  2.0/16.0, 10.0/16.0,
       12.0/16.0,  4.0/16.0, 14.0/16.0,  6.0/16.0,
        3.0/16.0, 11.0/16.0,  1.0/16.0,  9.0/16.0,
       15.0/16.0,  7.0/16.0, 13.0/16.0,  5.0/16.0
    );
    return m[(p.y & 3) * 4 + (p.x & 3)];
}

// Exact inverse of ImpostorBaker.HemiOctToDir: maps unit upper-hemisphere direction (y >= 0) -> [0..1]^2
vec2 dirToHemiOct(vec3 d) {
    vec3 v = d / (abs(d.x) + abs(d.y) + abs(d.z) + 1e-6);
    float x = v.x + v.z;
    float y = v.x - v.z;
    return vec2(x, y) * 0.5 + 0.5;
}

void sampleCell(vec2 cellIdx, float gridSize, vec2 localUV, out vec4 alb, out vec4 nrm) {
    // Clamp slightly inside the cell so bilinear taps never bleed from neighboring viewing angles
    vec2 safeUV = clamp(localUV, vec2(0.01), vec2(0.99));
    vec2 atlasUV = (cellIdx + safeUV) / gridSize;
    alb = texture(u_ImpAlbedo, vec3(atlasUV, 0.0));
    nrm = texture(u_ImpNormalDepth, vec3(atlasUV, 0.0));
}

void main() {
    float fade = v_TintFade.a;
    if (fade < 0.999) {
        float thresh = bayer4(ivec2(gl_FragCoord.xy));
        if (v_FadeDist.x > 0.5) {
            if (fade <= thresh) discard;
        } else {
            if (fade <= (1.0 - thresh)) discard;
        }
    }

    float grid = pc.gridParams.x;
    float cellsMax = grid - 1.0;
    vec2 octCoord = clamp(dirToHemiOct(v_LocalView), vec2(0.0), vec2(1.0)) * cellsMax;

    vec3 albedo;
    vec3 objN;
    if (v_FadeDist.y > 220.0) {
        // Fast 1-tap nearest octahedral cell beyond 220 m (3x less texture bandwidth on distant forest horizons!)
        vec2 nearestCell = clamp(floor(octCoord + 0.5), vec2(0.0), vec2(cellsMax));
        vec4 a0, n0;
        sampleCell(nearestCell, grid, v_QuadUV, a0, n0);
        if (a0.a < pc.gridParams.w) discard;
        albedo = a0.rgb * v_TintFade.rgb;
        objN = normalize(n0.xyz * 2.0 - 1.0);
    } else {
        // 3-tap barycentric interpolation across the nearest octahedral triangle up close -> zero angle popping!
        vec2 baseCell = floor(octCoord);
        vec2 frac = octCoord - baseCell;

        vec2 c0 = clamp(baseCell, vec2(0.0), vec2(cellsMax));
        vec2 c1, c2;
        vec3 w;
        if (frac.x >= frac.y) {
            c1 = clamp(baseCell + vec2(1.0, 0.0), vec2(0.0), vec2(cellsMax));
            c2 = clamp(baseCell + vec2(1.0, 1.0), vec2(0.0), vec2(cellsMax));
            w = vec3(1.0 - frac.x, frac.x - frac.y, frac.y);
        } else {
            c1 = clamp(baseCell + vec2(0.0, 1.0), vec2(0.0), vec2(cellsMax));
            c2 = clamp(baseCell + vec2(1.0, 1.0), vec2(0.0), vec2(cellsMax));
            w = vec3(1.0 - frac.y, frac.y - frac.x, frac.x);
        }

        vec4 a0, n0, a1, n1, a2, n2;
        sampleCell(c0, grid, v_QuadUV, a0, n0);
        sampleCell(c1, grid, v_QuadUV, a1, n1);
        sampleCell(c2, grid, v_QuadUV, a2, n2);

        float alpha = a0.a * w.x + a1.a * w.y + a2.a * w.z;
        if (alpha < pc.gridParams.w) discard;

        vec3 ow = vec3(w.x * a0.a, w.y * a1.a, w.z * a2.a);
        float owSum = max(ow.x + ow.y + ow.z, 1e-4);
        ow /= owSum;

        albedo = (a0.rgb * ow.x + a1.rgb * ow.y + a2.rgb * ow.z) * v_TintFade.rgb;
        objN = normalize((n0.xyz * 2.0 - 1.0) * ow.x + (n1.xyz * 2.0 - 1.0) * ow.y + (n2.xyz * 2.0 - 1.0) * ow.z);
    }
    vec3 worldN = normalize(qrot(v_Rot, objN));

    out_RT0 = vec4(clamp(albedo, 0.0, 1.0), 1.0);
    out_RT1 = vec4(worldN * 0.5 + 0.5, pc.windTime.z > 0.01 ? 0.35 : 0.0);
    out_RT2 = vec4(pc.gridParams.z, pc.windTime.w, pc.gridParams.y, pc.windTime.z);
}
