#version 450

layout(location = 0) in vec2 inPosition;
layout(location = 1) in vec2 inUV;
layout(location = 2) in vec4 inColor;

layout(location = 0) out vec2 fragUV;
layout(location = 1) out vec4 fragColor;

layout(push_constant) uniform PushConstants {
    vec2 u_ScreenSize; // e.g., (1920, 1080)
} u_Push;

void main() {
    // Transform screen coordinates (0..ScreenSize) into NDC (-1..1)
    vec2 ndcPos = (inPosition / u_Push.u_ScreenSize) * 2.0 - 1.0;
    
    // Invert Y for Vulkan coordinate system
    ndcPos.y = -ndcPos.y;

    gl_Position = vec4(ndcPos, 0.0, 1.0);
    fragUV = inUV;
    fragColor = inColor;
}