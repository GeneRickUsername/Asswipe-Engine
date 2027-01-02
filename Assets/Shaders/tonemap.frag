#version 450

// HDR resolve. The lighting pass writes linear, pre-exposed radiance into an RGBA16F target (exposure is applied as
// the light is accumulated, as Fox Engine does, so fp16 keeps its precision around mid grey). This pass maps it to the
// display with the Gran Turismo curve (Hajime Uchimura, "HDR Theory and Practice", CEDEC 2017), the filmic operator
// MGSV-era Fox Engine titles shipped with: a toe, a long linear section (colours keep their ratios there) and a
// shoulder that rolls off to the display's peak.

// Before that it adds what happens in the lens (PictureEffectsPass.cs). What it writes is encoded as sRGB, which fxaa.frag needs.

layout(set = 0, binding = 0) uniform sampler2D u_Hdr;
layout(set = 0, binding = 1) uniform sampler2D u_Bloom;
layout(set = 0, binding = 2) uniform sampler2D u_Flare;
layout(set = 0, binding = 3) uniform sampler2D u_Dirt;

layout(push_constant) uniform Push {
    vec4 curve;  // x P max display brightness, y a contrast, z m start of the linear section, w l its length
    vec4 curve2; // x c black tightness, y b pedestal, zw unused
    vec4 lens;   // how strong: x bloom, y dirt on the lens, z flares, w how much darker the corners are
    vec4 eyes, body, how, spot; // what the player's body does to the picture (body_view.glsl)
} pc;

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color;

#include "body_view.glsl"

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
    vec3 hdr = texelFetch(u_Hdr, ivec2(gl_FragCoord.xy), 0).rgb;
    if (any(isnan(hdr)) || any(isinf(hdr))) hdr = vec3(0.0);
    hdr = max(hdr, vec3(0.0));
    vec2 size = vec2(textureSize(u_Hdr, 0)), uv = gl_FragCoord.xy / size;
    vec3 bloom = textureLod(u_Bloom, uv, 0.0).rgb, flare = textureLod(u_Flare, uv, 0.0).rgb;
    if (any(isnan(bloom)) || any(isinf(bloom))) bloom = vec3(0.0);
    if (any(isnan(flare)) || any(isinf(flare))) flare = vec3(0.0);
    float dirt = textureLod(u_Dirt, uv, 0.0).r;
    hdr += bloom * pc.lens.x + (bloom + flare) * dirt * pc.lens.y + flare * pc.lens.z * (0.6 + dirt * 0.8);
    vec2 off = uv - 0.5;
    hdr *= 1.0 - pc.lens.w * smoothstep(0.1, 0.5, dot(off, off));
    out_Color = vec4(LinearToSrgb(ThroughBody(clamp(GranTurismo(hdr), 0.0, 1.0), uv, size.x / size.y, pc.eyes, pc.body, pc.how, pc.spot)), 1.0);
}
