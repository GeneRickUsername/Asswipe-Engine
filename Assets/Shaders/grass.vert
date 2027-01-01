#version 450

// Ghost of Tsushima-style opaque 3D Cubic-Bezier grass blade vertex shader.
// Draws 15-vert (5-tri) Near blades, 9-vert (3-tri) Mid blades, and 3-vert (1-tri) Far horizon blades
// via 3 vkCmdDrawIndirect calls. Zero vertex buffer, zero discard -> full hardware Early-Z!

struct GpuGrassBlade {
    vec4 posHeight;    // xyz = base relative to camera (m), w = height (m)
    vec4 dirWidth;     // xy = facing cos,sin; z = width (m); w = packed (dryness + shade)
    vec4 upAndBend;    // xyz = world up normal, w = crush [0..1]
    vec4 pushPhase;    // xyz = world horizontal trampling push, w = world-anchored wind wave phase
};

layout(std430, set = 0, binding = 0) readonly buffer BladeBuffer {
    GpuGrassBlade blades[];
};

layout(push_constant) uniform GrassPush {
    mat4 viewProj;
    vec4 windParams;   // x = time (s), y = windStrength, z = lodMode (0 = 15v Near, 1 = 9v Mid, 2 = 3v Far), w = unused
    vec4 baseColorA;   // rgb = lush linear meadow grass base, w = unused
    vec4 tipColorA;    // rgb = sunlit linear meadow tip, w = unused
} pc;

layout(location = 0) out vec3 v_Normal;
layout(location = 1) out float v_T;        // 0 at soil root -> 1 at sunlit blade tip
layout(location = 2) out float v_Edge;     // -1 left edge -> 0 center spine -> +1 right edge
layout(location = 3) flat out vec3 v_DryShadeCrush; // x = dryness [0..1], y = clump shade, z = crush [0..1]

// Near LOD (15 verts = 5 tris = 2 quads + pointed tip — Ghost of Tsushima high-LOD topology)
void nearVertex(int vid, out float t, out float side) {
    const float ts[15] = float[15](
        0.00, 0.00, 0.42,  0.00, 0.42, 0.42,
        0.42, 0.42, 0.78,  0.42, 0.78, 0.78,
        0.78, 0.78, 1.00
    );
    const float ss[15] = float[15](
       -1.0,  1.0,  1.0,  -1.0,  1.0, -1.0,
       -1.0,  1.0,  1.0,  -1.0,  1.0, -1.0,
       -1.0,  1.0,  0.0
    );
    t = ts[vid];
    side = ss[vid];
}

// Mid LOD (9 verts = 3 tris = 1 quad + pointed tip)
void midVertex(int vid, out float t, out float side) {
    const float ts[9] = float[9](
        0.00, 0.00, 0.56,  0.00, 0.56, 0.56,
        0.56, 0.56, 1.00
    );
    const float ss[9] = float[9](
       -1.0,  1.0,  1.0,  -1.0,  1.0, -1.0,
       -1.0,  1.0,  0.0
    );
    t = ts[vid];
    side = ss[vid];
}

// Far LOD (3 verts = 1 crisp tapered horizon triangle)
void farVertex(int vid, out float t, out float side) {
    const float ts[3] = float[3](0.00, 0.00, 1.00);
    const float ss[3] = float[3](-1.0, 1.0, 0.0);
    t = ts[vid];
    side = ss[vid];
}

void main() {
    GpuGrassBlade b = blades[gl_InstanceIndex];
    float t, side;
    if (pc.windParams.z < 0.5)      nearVertex(gl_VertexIndex % 15, t, side);
    else if (pc.windParams.z < 1.5) midVertex(gl_VertexIndex % 9, t, side);
    else                            farVertex(gl_VertexIndex % 3, t, side);

    vec3 up = normalize(b.upAndBend.xyz);
    vec3 refAxis = abs(up.y) < 0.92 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    vec3 basisX = normalize(cross(refAxis, up));
    vec3 basisZ = cross(up, basisX);

    vec3 faceDir = normalize(basisX * b.dirWidth.x + basisZ * b.dirWidth.y);
    vec3 sideDir = normalize(cross(up, faceDir));

    float h = b.posHeight.w;
    float w = b.dirWidth.z * (1.0 - t * t * 0.82); // graceful tapered ribbon

    // Rolling 2-octave world-anchored wind waves sweeping across the 200 m meadow
    float time = pc.windParams.x;
    float wavePhase = b.pushPhase.w;
    float gust = 0.35 + sin(time * 1.85 - wavePhase) * 0.55 + sin(time * 3.6 - wavePhase * 1.85) * 0.28;
    vec3 windDir = normalize(basisX * 0.84 + basisZ * 0.54);
    vec3 windVec = windDir * (gust * pc.windParams.y * h);

    // Trampling push + crush from CubeSphere SurfaceInteractionField (skeleton limbs & wheels)
    float crush = clamp(b.upAndBend.w, 0.0, 1.0);
    vec3 push = b.pushPhase.xyz;
    float pushLen = length(push);
    vec3 bendDir = pushLen > 0.02 ? (push / pushLen) : faceDir;
    vec3 effSideDir = normalize(mix(sideDir, normalize(cross(up, bendDir) + vec3(1e-5)), crush * 0.85));

    // Sweeping waist-high Ghost of Tsushima horizontal arch (constant arc length when crushed so blades never stretch!)
    float droopRand = fract(sin(wavePhase * 12.9898) * 43758.5453);
    float naturalLean = mix(0.60, 1.12, droopRand);
    float totalLean = mix(naturalLean, 0.78, crush) * h;
    float effHeight = h * mix(1.0, 0.24, crush);

    // 4-point Cubic Bezier spine: rises smoothly then sweeps horizontally across neighboring blades
    vec3 P0 = vec3(0.0);
    vec3 P1 = up * (effHeight * 0.45) + faceDir * (totalLean * 0.16) + windVec * (0.16 * (1.0 - crush * 0.7));
    vec3 P2 = up * (effHeight * 0.80) + bendDir * (totalLean * 0.62) + windVec * (0.58 * (1.0 - crush * 0.7));
    vec3 P3 = up * (effHeight * 0.74) + bendDir * totalLean + windVec * (1.0 - crush * 0.7);

    float u = 1.0 - t;
    vec3 spine = (u*u*u)*P0 + (3.0*u*u*t)*P1 + (3.0*u*t*t)*P2 + (t*t*t)*P3;
    // Exact analytic Bezier tangent B'(t)
    vec3 tang = normalize(3.0*u*u*(P1 - P0) + 6.0*u*t*(P2 - P1) + 3.0*t*t*(P3 - P2) + vec3(1e-5));

    // Curved V-fold normal biased gently upward so shaded blade backs receive rich sky fill (Ghost of Tsushima look!)
    vec3 bladeFaceN = normalize(cross(effSideDir, tang));
    if (dot(bladeFaceN, up) < 0.0) bladeFaceN = -bladeFaceN;
    vec3 curvedN = normalize(bladeFaceN + effSideDir * (side * 0.34));
    vec3 finalN = normalize(mix(up, curvedN, smoothstep(0.0, 0.55, t) * 0.68));

    // Ghost of Tsushima view-space anti-aliasing: widen/twist edge-on blades so thin blades read lush without shimmer
    vec3 viewDir = normalize(-b.posHeight.xyz + vec3(1e-5));
    float edgeOn = 1.0 - abs(dot(bladeFaceN, viewDir));
    vec3 camRight = normalize(cross(up, viewDir) + vec3(1e-5));
    float rightSign = dot(effSideDir, camRight) >= 0.0 ? 1.0 : -1.0;
    vec3 ribbonDir = normalize(mix(effSideDir, camRight * rightSign, smoothstep(0.55, 0.96, edgeOn) * 0.62));
    float aaWidth = w * (1.0 + edgeOn * 0.45);

    vec3 relPos = b.posHeight.xyz + spine + ribbonDir * (side * aaWidth * 0.5) - bladeFaceN * (abs(side) * aaWidth * 0.14);

    gl_Position = pc.viewProj * vec4(relPos, 1.0);
    v_Normal = finalN;
    v_T = t;
    v_Edge = side;

    float packed = b.dirWidth.w;
    v_DryShadeCrush = vec3(floor(packed) / 255.0, fract(packed) * 2.0, crush);
}
