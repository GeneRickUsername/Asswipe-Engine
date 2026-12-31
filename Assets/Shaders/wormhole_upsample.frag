#version 460
#extension GL_GOOGLE_include_directive : require
#include "wormhole.glsl"

// Full-resolution depth-aware composite of the half-res 4D wormhole RT buffer (WormholePass.cs).
// Preserves 100% native-resolution foreground silhouettes (hands, weapons, characters) with zero haloing.

layout(set = 0, binding = 6) uniform sampler2D u_SceneDepth;
layout(set = 0, binding = 8) uniform sampler2D u_Before;
layout(set = 0, binding = 15) uniform sampler2D u_WormholeHalf;

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color;

const float FOREVER = 1e9;

float SceneDepth(ivec2 pixel) {
    float depth = texelFetch(u_SceneDepth, pixel, 0).r;
    float near = holes[pc.at.x].forward.w, far = holes[pc.at.x].right.w;
    return depth > 0.0 ? near * far / (depth * (far - near) + near) : FOREVER;
}

void main() {
    Hole hole = holes[pc.at.x];
    bool inside = hole.throat.y > 0.5;
    vec4 wh = textureLod(u_WormholeHalf, inUV, 0.0);
    if (wh.a <= 0.002) discard;

    if (!inside) {
        float a = hole.nearCenter.w;
        float lensMaxR = a * clamp(hole.lens.z, 3.0, 3.8);
        vec2 ndc = inUV * 2.0 - 1.0;
        vec3 camFwd = hole.forward.xyz;
        vec3 rayWorld = normalize(camFwd + hole.right.xyz * ndc.x - hole.up.xyz * ndc.y);

        vec3 toMouth = hole.nearCenter.xyz - hole.cameraWorld.xyz;
        float camDist = length(toMouth);
        float toward = dot(toMouth, rayWorld);
        if (camDist >= lensMaxR && toward <= 0.0) discard;

        float pastSq = max(0.0, camDist * camDist - max(toward, 0.0) * max(toward, 0.0));
        if (pastSq >= lensMaxR * lensMaxR) discard;

        float entryDist = camDist > lensMaxR
            ? max(0.0, toward - sqrt(max(0.0, lensMaxR * lensMaxR - pastSq)))
            : 0.0;
        if (entryDist > 0.0) {
            ivec2 sz = textureSize(u_SceneDepth, 0);
            ivec2 px = clamp(ivec2(inUV * vec2(sz)), ivec2(0), sz - ivec2(1));
            float sceneDist = SceneDepth(px) / max(dot(rayWorld, camFwd), 1e-4);
            if (sceneDist < entryDist) discard;
        }
    }

    vec3 orig = textureLod(u_Before, inUV, 0.0).rgb;
    vec3 color = orig * (1.0 - wh.a) + wh.rgb;
    if (any(isnan(color)) || any(isinf(color))) color = orig;
    out_Color = vec4(clamp(color, vec3(0.0), vec3(60000.0)), 1.0);
}
