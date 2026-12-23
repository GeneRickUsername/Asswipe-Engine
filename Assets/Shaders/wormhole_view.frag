#version 460
#extension GL_GOOGLE_include_directive : require
#include "wormhole.glsl"

// Fills the near mouth with what is behind the far one. A ray that meets it bounces off the sphere, is mirrored from front to
// back and goes on from the matching point of the other sphere (Wormhole.cs has the same rule for bodies and shots). Toward the
// rim light gets bent further than that, as it is around a real one.
layout(set = 0, binding = 4) uniform sampler2D u_Smooth;
layout(set = 0, binding = 5) uniform sampler2D u_Exact;
layout(set = 0, binding = 6) uniform sampler2D u_SceneDepth;

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color;

// Where in the atlas a direction from the capture point is seen.
vec2 Place(vec3 way) {
    int face = FaceOf(way);
    vec4 clip = holes[pc.at.x].toFace[face] * vec4(way, 1.0);
    float size = holes[pc.at.x].capture.w;
    vec2 pixel = clamp((clip.xy / clip.w * 0.5 + 0.5) * size, vec2(0.5), vec2(size - 0.5));
    return pixel + vec2(face % 3, face / 3) * size;
}

void main() {
    vec2 at = inUV * 2.0 - 1.0;
    vec3 forward = holes[pc.at.x].forward.xyz;
    vec3 way = normalize(forward + holes[pc.at.x].right.xyz * at.x - holes[pc.at.x].up.xyz * at.y);
    vec3 middle = holes[pc.at.x].near.xyz;
    float radius = holes[pc.at.x].near.w;
    float toward = dot(middle, way), under = radius * radius - dot(middle, middle) + toward * toward;
    if (toward <= 0.0 || under < 0.0) discard;
    float distance = toward - sqrt(under);

    float depth = texelFetch(u_SceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float near = holes[pc.at.x].forward.w, far = holes[pc.at.x].right.w;
    if (depth > 0.0 && near * far / (depth * (far - near) + near) < distance * dot(way, forward)) discard;

    vec3 normal = (way * distance - middle) / radius;
    vec3 back = reflect(way, normal);
    // How far off the middle of the disc: 0 straight in, 1 at the rim.
    float off = length(cross(way, normal));
    if (off > 1e-4) {
        float more = holes[pc.at.x].far.w * off / sqrt(max(1.0 - off * off, 1e-3));
        more = min(more, max(acos(clamp(dot(back, normal), -1.0, 1.0)) * -1.0 + 1.55, 0.0)); // but never into the sphere again
        vec3 axis = normalize(cross(-way, back));
        back = back * cos(more) + cross(axis, back) * sin(more) + axis * dot(axis, back) * (1.0 - cos(more));
    }
    vec4 undo = vec4(-holes[pc.at.x].nearFacing.xyz, holes[pc.at.x].nearFacing.w);
    vec3 outward = Turn(undo, normal), onward = Turn(undo, back);
    outward.z = -outward.z;
    onward.z = -onward.z;
    vec3 from = holes[pc.at.x].far.xyz + Turn(holes[pc.at.x].farFacing, outward) * radius;
    onward = normalize(Turn(holes[pc.at.x].farFacing, onward));

    // The views know how far everything is from where they were taken: walk along the ray to where it is that far from there.
    float along = dot(from, onward), square = dot(from, from);
    vec3 seen = onward;
    for (int i = 0; i < 8; i++) {
        float reach = texelFetch(u_Exact, ivec2(Place(seen)), 0).a;
        seen = from + onward * max(0.0, sqrt(max(along * along - square + reach * reach, 0.0)) - along);
    }
    out_Color = vec4(textureLod(u_Smooth, Place(seen) / vec2(textureSize(u_Smooth, 0)), 0.0).rgb, 1.0);
}
