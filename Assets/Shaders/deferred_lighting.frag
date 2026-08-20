#version 450

layout(set = 0, binding = 0) uniform sampler2D u_RT0;
layout(set = 0, binding = 1) uniform sampler2D u_RT1; // Encoded Normals (RGB)
layout(set = 0, binding = 2) uniform sampler2D u_RT2;
layout(set = 0, binding = 3) uniform sampler2D u_DepthMap;

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color; // Active Swapchain Target

void main() {
    ivec2 pixelCoord = ivec2(gl_FragCoord.xy);
    
    // Fetch encoded normal [0, 1] range from RT1
    vec4 rt1 = texelFetch(u_RT1, pixelCoord, 0);
    vec4 rt0 = texelFetch(u_RT0, pixelCoord, 0);

    // Decode [0, 1] normal map data back to [-1, 1] unit vectors
    vec3 N = rt1.rgb * 2.0 - 1.0;

    // Output mapped normal vector directly as RGB color (visualizes directions)
    out_Color = vec4(rt0.xyz, 1.0);
}