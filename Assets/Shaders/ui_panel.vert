#version 450

// Widgets on a panel in the world. The vertices are those of ui.vert, but in pixels of the panel's own canvas.
layout(location = 0) in vec2 inPos;
layout(location = 1) in vec2 inUV;
layout(location = 2) in vec4 inColor;
layout(location = 3) in vec4 inBorderColor;
layout(location = 4) in vec4 inShape;
layout(location = 5) in vec4 inParams;
layout(location = 6) in vec4 inClip;

layout(push_constant) uniform PushConstants {
    mat4 place; // canvas pixels -> clip space
} pc;

layout(location = 0) out vec2 outUV;
layout(location = 1) out vec4 outColor;
layout(location = 2) out vec4 outBorderColor;
layout(location = 3) out vec4 outShape;
layout(location = 4) out vec4 outParams;
layout(location = 5) flat out vec4 outClip;
layout(location = 6) out vec2 outPos;

void main() {
    gl_Position = pc.place * vec4(inPos, 0.0, 1.0);
    outUV = inUV;
    outColor = inColor;
    outBorderColor = inBorderColor;
    outShape = inShape;
    outParams = inParams;
    outClip = inClip;
    outPos = inPos;
}
