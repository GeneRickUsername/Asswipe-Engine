#version 450

// Procedural GPU Helical Spring Vertex Shader (vertexLayout: None, zero vertex buffer!)
// Generates a smooth 6-sided helical wire tube per instance directly from gl_VertexIndex,
// compressing/expanding dynamically between startPos and endPos with ZERO wire squashing.
// Pairs directly with Assets/Shaders/gbuffer.frag for full deferred PBR lighting & reversed-Z depth.

const uint RING_SEGMENTS   = 6u;    // 6-sided wire cross-section (smooth normals)
const uint LENGTH_SEGMENTS = 96u;   // 96 axial segments along the helix (1,152 tris/spring)
const float TWO_PI         = 6.28318530718;

struct SpringInstance {
    vec4 startPosAndCoilR;   // xyz = start position (relative to view origin), w = coil radius (m)
    vec4 endPosAndWireR;     // xyz = end position (relative to view origin),   w = wire radius (m)
    vec4 params;             // x = turns, y = ovalAspect (1.0 = round, >1 = oval mag spring), z = glow, w = unused
    vec4 colorAndPad;        // rgb = wire albedo color, a = 1.0
};

layout(std430, set = 1, binding = 0) readonly buffer SpringBuffer {
    SpringInstance springs[];
};

layout(push_constant) uniform PushConstants {
    mat4 viewProjection;
} pc;

// Exact same stage outputs as gbuffer.vert so gbuffer.frag shades springs natively!
layout(location = 0) out vec3 outWorldPos;
layout(location = 1) out vec3 outNormal;
layout(location = 2) out vec2 outUV;
layout(location = 3) out vec4 outColor;
layout(location = 4) out vec2 outUV2;
layout(location = 5) flat out vec2 outTriangleData;
layout(location = 6) flat out uint outMaterialSlot;
layout(location = 7) flat out uint outDamageLayer;
layout(location = 8) flat out float outGlow;

void buildBasis(vec3 axis, out vec3 u, out vec3 v) {
    vec3 ref = (abs(axis.x) < 0.9) ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 0.0, 1.0);
    u = normalize(cross(axis, ref));
    v = cross(axis, u);
}

void evalHelix(
    vec3 p0, vec3 p1, vec3 u, vec3 v,
    float coilR, float turns, float ovalAspect, float t,
    out vec3 center, out vec3 tangent, out vec3 radialDir
) {
    float theta = t * turns * TWO_PI;
    float c = cos(theta);
    float s = sin(theta);

    // Centerline C(t)
    vec3 radial = u * (c * coilR) + v * (s * coilR * ovalAspect);
    center = mix(p0, p1, t) + radial;

    // Analytic derivative dC/dt for exact Frenet frame (zero wire squashing!)
    float omega = turns * TWO_PI;
    vec3 dRadial = (-u * (s * coilR) + v * (c * coilR * ovalAspect)) * omega;
    tangent = normalize((p1 - p0) + dRadial);
    radialDir = normalize(radial);
}

void main() {
    SpringInstance sp = springs[gl_InstanceIndex];

    vec3 p0 = sp.startPosAndCoilR.xyz;
    vec3 p1 = sp.endPosAndWireR.xyz;
    float coilR = max(sp.startPosAndCoilR.w, 0.0002);
    float wireR = max(sp.endPosAndWireR.w, 0.0001);
    float turns = max(sp.params.x, 1.0);
    float ovalAspect = max(sp.params.y, 1.0);

    vec3 delta = p1 - p0;
    float len = length(delta);
    vec3 axis = (len > 1e-5) ? (delta / len) : vec3(0.0, 1.0, 0.0);

    vec3 basisU, basisV;
    buildBasis(axis, basisU, basisV);

    // Decode quad index (length segment i, ring segment j) and triangle corner (0..5)
    uint quadIdx = gl_VertexIndex / 6u;
    uint corner  = gl_VertexIndex % 6u;
    uint segI    = quadIdx / RING_SEGMENTS;
    uint ringJ   = quadIdx % RING_SEGMENTS;

    // 2 triangles per quad: (0,0)-(1,0)-(1,1) and (0,0)-(1,1)-(0,1)
    uint di = (corner == 1u || corner == 2u || corner == 4u) ? 1u : 0u;
    uint dj = (corner == 2u || corner == 4u || corner == 5u) ? 1u : 0u;

    float t = float(segI + di) / float(LENGTH_SEGMENTS);
    float phi = float((ringJ + dj) % RING_SEGMENTS) / float(RING_SEGMENTS) * TWO_PI;

    vec3 center, tangent, radialDir;
    evalHelix(p0, p1, basisU, basisV, coilR, turns, ovalAspect, t, center, tangent, radialDir);

    // Orthonormal cross-section frame (N, B) perpendicular to helix tangent
    vec3 binorm = normalize(cross(tangent, radialDir));
    vec3 norm   = cross(binorm, tangent);
    vec3 surfNormal = normalize(norm * cos(phi) + binorm * sin(phi));

    vec3 worldPos = center + surfNormal * wireR;

    outWorldPos     = worldPos;
    outNormal       = surfNormal;
    outUV           = vec2(t * turns, float(ringJ + dj) / float(RING_SEGMENTS));
    outColor        = vec4(sp.colorAndPad.rgb, 1.0);
    outUV2          = outUV;
    outTriangleData = vec2(0.0, 0.0);
    outMaterialSlot = 0u; // Uses vertex color + default metallic shading in gbuffer.frag
    outDamageLayer  = 0u;
    outGlow         = sp.params.z;

    gl_Position = pc.viewProjection * vec4(worldPos, 1.0);
}
