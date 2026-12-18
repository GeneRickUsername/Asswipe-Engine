#version 450

layout(location = 0) in vec2 inPos;          // framebuffer pixels, origin top-left
layout(location = 1) in vec2 inUV;
layout(location = 2) in vec4 inColor;
layout(location = 3) in vec4 inBorderColor;
layout(location = 4) in vec4 inShape;        // xy: offset from rect centre (px), zw: half size (px)
layout(location = 5) in vec4 inParams;       // x: corner radius, y: border thickness, z: mode
layout(location = 6) in vec4 inClip;         // clip rect in pixels: x0, y0, x1, y1

layout(push_constant) uniform PushConstants {
    vec2 screenSize;
} pc;

layout(location = 0) out vec2 outUV;
layout(location = 1) out vec4 outColor;
layout(location = 2) out vec4 outBorderColor;
layout(location = 3) out vec4 outShape;
layout(location = 4) out vec4 outParams;
layout(location = 5) flat out vec4 outClip;

void main() {
    // Pixels -> NDC. Vulkan clip space has +Y down, which matches top-left pixel origin.
    vec2 ndc = (inPos / pc.screenSize) * 2.0 - 1.0;
    gl_Position = vec4(ndc, 0.0, 1.0);

    outUV = inUV;
    outColor = inColor;
    outBorderColor = inBorderColor;
    outShape = inShape;
    outParams = inParams;
    outClip = inClip;
}
