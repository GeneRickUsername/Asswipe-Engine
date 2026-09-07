#version 450

layout(location = 0) in vec2 inPos;   // Screen position in pixels
layout(location = 1) in vec2 inUV;    // Font Atlas UV
layout(location = 2) in vec4 inColor; // Text Color

layout(push_constant) uniform PushConstants {
    vec2 screenSize; // e.g. vec2(1920.0, 1080.0)
} pc;

layout(location = 0) out vec2 outUV;
layout(location = 1) out vec4 outColor;

void main() {
    // Convert Pixel Coordinates (0..Width, 0..Height) to NDC (-1..1, -1..1)
    vec2 ndcPos = (inPos / pc.screenSize) * 2.0 - 1.0;
    
    // Invert Y for Vulkan coordinate space (+Y is Down)
    gl_Position = vec4(ndcPos.x, ndcPos.y, 0.0, 1.0);
    
    outUV = inUV;
    outColor = inColor;
}