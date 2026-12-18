#version 450

layout(location = 0) in vec2 inUV;
layout(location = 1) in vec4 inColor;
layout(location = 2) in vec4 inBorderColor;
layout(location = 3) in vec4 inShape;
layout(location = 4) in vec4 inParams;
layout(location = 5) flat in vec4 inClip;   // clip rect in pixels (replaces the scissor so clipped widgets still batch)

layout(set = 0, binding = 0) uniform sampler2D uiTexture;

layout(location = 0) out vec4 outFragColor;

// Signed distance to a rounded box centred at the origin.
float roundedBoxSdf(vec2 p, vec2 halfSize, float radius) {
    vec2 q = abs(p) - halfSize + vec2(radius);
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

void main() {
    // gl_FragCoord.xy is the pixel centre in framebuffer pixels, top-left origin like the vertex positions.
    if (gl_FragCoord.x < inClip.x || gl_FragCoord.y < inClip.y || gl_FragCoord.x >= inClip.z || gl_FragCoord.y >= inClip.w) discard;

    float mode = inParams.z;

    if (mode > 0.5) {
        // Textured quad (FontStashSharp glyph atlas or image): tint by vertex colour.
        outFragColor = inColor * texture(uiTexture, inUV);
        return;
    }

    vec2 halfSize = inShape.zw;
    float radius = clamp(inParams.x, 0.0, min(halfSize.x, halfSize.y));
    float border = inParams.y;

    float dist = roundedBoxSdf(inShape.xy, halfSize, radius);
    float coverage = clamp(0.5 - dist, 0.0, 1.0);   // 1px anti-aliased edge

    vec4 color = inColor;
    if (border > 0.0) {
        float borderMix = clamp(dist + border + 0.5, 0.0, 1.0);
        color = mix(inColor, inBorderColor, borderMix);
    }

    outFragColor = vec4(color.rgb, color.a * coverage);
    if (outFragColor.a <= 0.001) discard;
}
