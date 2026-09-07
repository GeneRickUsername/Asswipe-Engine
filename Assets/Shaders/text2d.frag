#version 450

layout(location = 0) in vec2 inUV;
layout(location = 1) in vec4 inColor;

layout(set = 0, binding = 0) uniform sampler2D fontAtlas;

layout(location = 0) out vec4 outFragColor;

void main() {
    // Sample alpha from atlas texture
    float alpha = texture(fontAtlas, inUV).a;
    
    if (alpha < 0.01) discard; // Performance optimization for transparent quad areas
    
    outFragColor = vec4(inColor.rgb, inColor.a * alpha);
}