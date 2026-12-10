#version 450

// HDR resolve. The lighting pass writes linear, pre-exposed radiance into an RGBA16F target (exposure is applied as
// the light is accumulated, as Fox Engine does, so fp16 keeps its precision around mid grey). This pass maps it to the
// display with the Gran Turismo curve (Hajime Uchimura, "HDR Theory and Practice", CEDEC 2017), the filmic operator
// MGSV-era Fox Engine titles shipped with: a toe, a long linear section (colours keep their ratios there) and a
// shoulder that rolls off to the display's peak.

layout(set = 0, binding = 0) uniform sampler2D u_Hdr;

layout(push_constant) uniform Push {
    vec4 curve;  // x P max display brightness, y a contrast, z m start of the linear section, w l its length
    vec4 curve2; // x c black tightness, y b pedestal, z = 1 to encode sRGB here (UNORM swapchain), w unused
} pc;

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color;

vec3 GranTurismo(vec3 x) {
    float P = pc.curve.x, a = pc.curve.y, m = pc.curve.z, l = pc.curve.w;
    float c = pc.curve2.x, b = pc.curve2.y;
    float l0 = ((P - m) * l) / a;
    float S0 = m + l0;
    float S1 = m + a * l0;
    float C2 = (a * P) / (P - S1);
    float CP = -C2 / P;

    vec3 w0 = vec3(1.0) - smoothstep(vec3(0.0), vec3(m), x);
    vec3 w2 = step(vec3(S0), x);
    vec3 w1 = vec3(1.0) - w0 - w2;

    vec3 T = m * pow(max(x, vec3(0.0)) / m, vec3(c)) + b; // toe
    vec3 S = P - (P - S1) * exp(CP * (x - S0));           // shoulder
    vec3 L = m + a * (x - m);                             // linear
    return T * w0 + L * w1 + S * w2;
}

vec3 LinearToSrgb(vec3 c) {
    return mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
}

void main() {
    vec3 hdr = max(texelFetch(u_Hdr, ivec2(gl_FragCoord.xy), 0).rgb, vec3(0.0));
    vec3 ldr = clamp(GranTurismo(hdr), 0.0, 1.0);
    if (pc.curve2.z > 0.5) ldr = LinearToSrgb(ldr);
    out_Color = vec4(ldr, 1.0);
}
