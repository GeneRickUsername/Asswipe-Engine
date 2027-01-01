#version 450

// Ghost of Tsushima-style opaque 3D Cubic-Bezier grass blade vertex shader.
// Draws 21-vertex (7-tri) curved blades for Near LOD and 9-vertex (3-tri) blades for Mid LOD via vkCmdDrawIndirect.
// Zero vertex buffer, zero discard -> full hardware Early-Z rejection!

struct GpuGrassBlade {
    vec4 posHeight;    // xyz = base relative to camera (m), w = height (m)
    vec4 dirWidth;     // xy = facing cos,sin; z = width (m); w = packed (dryness + shade)
    vec4 upAndBend;    // xyz = world up normal, w = crush [0..1]
    vec4 pushPhase;    // xyz = world horizontal trampling push, w = wind phase
};

layout(std430, set = 0, binding = 0) readonly buffer BladeBuffer {
    GpuGrassBlade blades[];
};

layout(push_constant) uniform GrassPush {
    mat4 viewProj;
    vec4 windParams;   // x = time (s), y = windStrength, z = lodMode (0 = 21v Near, 1 = 9v Mid), w = unused
    vec4 baseColorA;   // rgb = lush linear meadow grass base, w = unused
    vec4 tipColorA;    // rgb = sunlit linear meadow tip, w = unused
} pc;

layout(location = 0) out vec3 v_Normal;
layout(location = 1) out float v_T;        // 0 at soil root -> 1 at sunlit blade tip
layout(location = 2) out float v_Edge;     // -1 left edge -> 0 center spine -> +1 right edge
layout(location = 3) flat out vec2 v_DryShade; // x = dryness [0..1], y = clump shade

// Near LOD (21 verts = 7 tris = 3 quads + pointed tip): (t, side)
void nearVertex(int vid, out float t, out float side) {
    const float ts[21] = float[21](
        0.00, 0.00, 0.32,  0.00, 0.32, 0.32,
        0.32, 0.32, 0.64,  0.32, 0.64, 0.64,
        0.64, 0.64, 0.86,  0.64, 0.86, 0.86,
        0.86, 0.86, 1.00
    );
    const float ss[21] = float[21](
       -1.0,  1.0,  1.0,  -1.0,  1.0, -1.0,
       -1.0,  1.0,  1.0,  -1.0,  1.0, -1.0,
       -1.0,  1.0,  1.0,  -1.0,  1.0, -1.0,
       -1.0,  1.0,  0.0
    );
    t = ts[vid];
    side = ss[vid];
}

// Mid LOD (9 verts = 3 tris = 1 quad + pointed tip): (t, side)
void midVertex(int vid, out float t, out float side) {
    const float ts[9] = float[9](
        0.00, 0.00, 0.55,  0.00, 0.55, 0.55,
        0.55, 0.55, 1.00
    );
    const float ss[9] = float[9](
       -1.0,  1.0,  1.0,  -1.0,  1.0, -1.0,
       -1.0,  1.0,  0.0
    );
    t = ts[vid];
    side = ss[vid];
}

void main() {
    GpuGrassBlade b = blades[gl_InstanceIndex];
    float t, side;
    if (pc.windParams.z < 0.5) nearVertex(gl_VertexIndex % 21, t, side);
    else                       midVertex(gl_VertexIndex % 9, t, side);

    vec3 up = normalize(b.upAndBend.xyz);
    vec3 refAxis = abs(up.y) < 0.92 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    vec3 basisX = normalize(cross(refAxis, up));
    vec3 basisZ = cross(up, basisX);

    vec3 faceDir = normalize(basisX * b.dirWidth.x + basisZ * b.dirWidth.y);
    vec3 sideDir = normalize(cross(up, faceDir));

    float h = b.posHeight.w;
    float w = b.dirWidth.z * (1.0 - t * t * 0.85); // organic tapered ribbon width

    // Rolling 2-octave wind waves across the meadow
    float time = pc.windParams.x;
    float phase = b.pushPhase.w;
    float wavePos = dot(b.posHeight.xyz, basisX) * 0.14 + dot(b.posHeight.xyz, basisZ) * 0.09;
    float gust = sin(time * 1.9 - wavePos) * 0.65 + sin(time * 3.8 - wavePos * 1.7 + phase) * 0.35;
    vec3 windVec = (basisX * 0.85 + basisZ * 0.52) * (gust * pc.windParams.y * h);

    // Trampling push + crush from SurfaceInteractionField (feet, prone bodies, vehicle wheels)
    float crush = clamp(b.upAndBend.w, 0.0, 1.0);
    vec3 push = b.pushPhase.xyz;
    float pushLen = length(push);
    vec3 bendDir = pushLen > 0.02 ? (push / pushLen) : faceDir;
    // Graceful organic droop (Ghost of Tsushima arch) that flattens cleanly when stepped on
    float droopRand = fract(phase * 0.3183099 * 3.71);
    float naturalLean = mix(0.36, 0.78, droopRand);
    float totalLean = mix(naturalLean, 1.08, crush) * h;
    float effHeight = h * mix(1.0, 0.22, crush);

    // 4-point Cubic Bezier spine: P0 (root) -> P1 -> P2 -> P3 (gracefully arched tip)
    vec3 P0 = vec3(0.0);
    vec3 P1 = up * (effHeight * 0.42) + faceDir * (totalLean * 0.14) + windVec * 0.14;
    vec3 P2 = up * (effHeight * 0.80) + bendDir * (totalLean * 0.56) + windVec * 0.55;
    vec3 P3 = up * (effHeight * 0.90) + bendDir * totalLean + windVec;

    float u = 1.0 - t;
    vec3 spine = (u*u*u)*P0 + (3.0*u*u*t)*P1 + (3.0*u*t*t)*P2 + (t*t*t)*P3;
    // Exact analytic Bezier tangent B'(t)
    vec3 tang = normalize(3.0*u*u*(P1 - P0) + 6.0*u*t*(P2 - P1) + 3.0*t*t*(P3 - P2) + vec3(1e-5));

    // Curved V-fold normal across blade width so grass catches soft sunlit edges (Ghost of Tsushima trick!)
    vec3 bladeFaceN = normalize(cross(sideDir, tang));
    vec3 curvedN = normalize(bladeFaceN + sideDir * (side * 0.36));
    // Blend root normal smoothly toward terrain up so blades melt seamlessly into the soil underneath
    vec3 finalN = normalize(mix(up, curvedN, smoothstep(0.0, 0.52, t)));

    // Ghost of Tsushima view-space anti-aliasing: gently widen/twist edge-on blades so thin blades never shimmer!
    vec3 viewDir = normalize(-b.posHeight.xyz + vec3(1e-5));
    float edgeOn = 1.0 - abs(dot(bladeFaceN, viewDir));
    vec3 camRight = normalize(cross(up, viewDir) + vec3(1e-5));
    float rightSign = dot(sideDir, camRight) >= 0.0 ? 1.0 : -1.0;
    vec3 ribbonDir = normalize(mix(sideDir, camRight * rightSign, smoothstep(0.65, 0.98, edgeOn) * 0.55));
    float aaWidth = w * (1.0 + edgeOn * 0.40);

    // Slight forward bow on the center spine (V-fold) for physical 3D stiffness
    vec3 relPos = b.posHeight.xyz + spine + ribbonDir * (side * aaWidth * 0.5) - bladeFaceN * (abs(side) * aaWidth * 0.14);

    gl_Position = pc.viewProj * vec4(relPos, 1.0);
    v_Normal = finalN;
    v_T = t;
    v_Edge = side;

    float packed = b.dirWidth.w;
    v_DryShade = vec2(floor(packed) / 255.0, fract(packed) * 2.0);
}
