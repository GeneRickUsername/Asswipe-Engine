#version 450

layout(location = 0) in vec2 fragUV;
layout(location = 1) in vec4 fragColor;

layout(location = 0) out vec4 outColor;

void main() {
    // Solid interior triangles pass UV = vec2(-1.0)
    if (fragUV.x < 0.0) {
        outColor = fragColor;
        return;
    }

    // Evaluate quadratic curve: f(u,v) = u^2 - v
    float f = fragUV.x * fragUV.x - fragUV.y;

    // Calculate screen-space derivatives for anti-aliasing
    vec2 px = dFdx(fragUV);
    vec2 py = dFdy(fragUV);
    float fx = 2.0 * fragUV.x * px.x - px.y;
    float fy = 2.0 * fragUV.x * py.x - py.y;
    float sd = f / sqrt(fx * fx + fy * fy); // Signed distance

    // Subpixel alpha coverage
    float alpha = clamp(0.5 - sd, 0.0, 1.0);

    if (alpha <= 0.0) {
        discard;
    }

    outColor = vec4(fragColor.rgb, fragColor.a * alpha);
}