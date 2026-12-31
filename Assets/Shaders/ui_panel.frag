#version 450

// ui.frag for a panel in the world: its pixels are not the picture's, so clipping and smooth edges go by the canvas.
layout(location = 0) in vec2 inUV;
layout(location = 1) in vec4 inColor;
layout(location = 2) in vec4 inBorderColor;
layout(location = 3) in vec4 inShape;
layout(location = 4) in vec4 inParams;
layout(location = 5) flat in vec4 inClip;
layout(location = 6) in vec2 inPos;

layout(set = 0, binding = 0) uniform sampler2D uiTexture;

layout(location = 0) out vec4 outFragColor;

float roundedBoxSdf(vec2 p, vec2 halfSize, float radius) {
    vec2 q = abs(p) - halfSize + vec2(radius);
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

void main() {
    // Before any discard, where they are still defined.
    vec2 across = dFdx(inUV), down = dFdy(inUV);
    float pixel = max(length(vec2(dFdx(inPos.x), dFdy(inPos.x))), length(vec2(dFdx(inPos.y), dFdy(inPos.y)))); // canvas pixels per pixel of the picture
    if (inPos.x < inClip.x || inPos.y < inClip.y || inPos.x >= inClip.z || inPos.y >= inClip.w) discard;

    if (inParams.z > 0.5) {
        // The atlas has no smaller copies of itself, so text far away averages what each pixel covers.
        vec4 sum = vec4(0.0);
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
                sum += textureLod(uiTexture, inUV + across * ((float(x) + 0.5) / 4.0 - 0.5) + down * ((float(y) + 0.5) / 4.0 - 0.5), 0.0);
        outFragColor = inColor * sum / 16.0;
        // Straight alpha: the color of empty texels doesn't count.
        if (sum.a > 0.0) outFragColor.rgb = inColor.rgb * min(sum.rgb / sum.a, vec3(1.0));
        return;
    }

    vec2 halfSize = inShape.zw;
    float radius = clamp(inParams.x, 0.0, min(halfSize.x, halfSize.y));
    float border = inParams.y;
    pixel = max(pixel, 1e-4);
    float dist = roundedBoxSdf(inShape.xy, halfSize, radius);
    float coverage = clamp(0.5 - dist / pixel, 0.0, 1.0);

    vec4 color = inColor;
    if (border > 0.0) color = mix(inColor, inBorderColor, clamp((dist + border) / pixel + 0.5, 0.0, 1.0));

    outFragColor = vec4(color.rgb, color.a * coverage);
    if (outFragColor.a <= 0.001) discard;
}
