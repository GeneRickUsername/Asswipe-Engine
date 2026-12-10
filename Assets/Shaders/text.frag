#version 450

layout(location = 0) in vec2 fragUV;
layout(location = 1) in vec4 fragColor;
layout(location = 2) in vec3 fragNormal; // Match location 2 from text.vert

// G-Buffer Render Target Outputs
layout(location = 0) out vec4 out_RT0; // Albedo / Color
layout(location = 1) out vec4 out_RT1; // Normals
layout(location = 2) out vec4 out_RT2; // Material Parameters

void main() {
    float alpha = 1.0;

    // Solid interior triangles pass UV = vec2(-1.0)
    if (fragUV.x >= 0.0) {
        // Evaluate quadratic curve: f(u,v) = u^2 - v
        float f = fragUV.x * fragUV.x - fragUV.y;

        // Screen-space derivatives for anti-aliasing
        vec2 px = dFdx(fragUV);
        vec2 py = dFdy(fragUV);
        float fx = 2.0 * fragUV.x * px.x - px.y;
        float fy = 2.0 * fragUV.x * py.x - py.y;
        float sd = f / sqrt(fx * fx + fy * fy); // Signed distance

        // Subpixel alpha coverage
        alpha = clamp(0.5 - sd, 0.0, 1.0);

        if (alpha <= 0.0) {
            discard;
        }
    }

    // Write to G-Buffer targets
    out_RT0 = vec4(fragColor.rgb, alpha);
    out_RT1 = vec4(0.5, 0.5, 1.0, 0.0); // Flat camera-facing normal (0, 0, 1) encoded; A: no view-dependent roughness
    out_RT2 = vec4(0.0, 0.5, 0.0, 0.0); // Roughness 0, specular 0.5, material ID 0, no SSS
}