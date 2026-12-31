#version 450

// Smooths jagged edges in the finished picture: finds edges by how bright pixels are, follows each to both of its ends, and moves the pixels along
// it by how far they are from the nearer one. After Timothy Lottes, "FXAA" (3.11, quality), 2009.

layout(set = 0, binding = 0) uniform sampler2D u_Shown;

layout(push_constant) uniform Push { vec4 how; } pc; // x = 1 on, y = 1 when what is written has to be linear (sRGB swapchain)

layout(location = 0) in vec2 inUV;
layout(location = 0) out vec4 out_Color;

const float LEAST = 0.0312, SHARE = 0.125, SUBPIXEL = 0.75;
const int STEPS = 12;
const float STEP[STEPS] = float[STEPS](1.0, 1.0, 1.0, 1.0, 1.0, 1.5, 2.0, 2.0, 2.0, 2.0, 4.0, 8.0);

float Bright(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }
float At(vec2 uv) { return Bright(textureLod(u_Shown, uv, 0.0).rgb); }

vec3 Smoothed(vec2 uv) {
    vec2 t = 1.0 / vec2(textureSize(u_Shown, 0));
    vec3 own = textureLod(u_Shown, uv, 0.0).rgb;
    float m = Bright(own), n = At(uv + vec2(0.0, -t.y)), s = At(uv + vec2(0.0, t.y)), w = At(uv + vec2(-t.x, 0.0)), e = At(uv + vec2(t.x, 0.0));
    float low = min(m, min(min(n, s), min(w, e))), high = max(m, max(max(n, s), max(w, e))), range = high - low;
    if (range < max(LEAST, high * SHARE)) return own;
    float nw = At(uv - t), se = At(uv + t), ne = At(uv + vec2(t.x, -t.y)), sw = At(uv + vec2(-t.x, t.y));

    float across = abs(-2.0 * w + nw + sw) + abs(-2.0 * m + n + s) * 2.0 + abs(-2.0 * e + ne + se);
    float down = abs(-2.0 * n + nw + ne) + abs(-2.0 * m + w + e) * 2.0 + abs(-2.0 * s + sw + se);
    bool level = across >= down;
    float a = level ? n : w, b = level ? s : e, stepBy = level ? t.y : t.x;
    float toA = abs(a - m), toB = abs(b - m), steep = max(toA, toB) * 0.25, middle;
    if (toA >= toB) { stepBy = -stepBy; middle = (a + m) * 0.5; } else middle = (b + m) * 0.5;

    // Along the edge, half a pixel over, until it isn't one any more.
    vec2 on = uv + (level ? vec2(0.0, stepBy * 0.5) : vec2(stepBy * 0.5, 0.0)), along = level ? vec2(t.x, 0.0) : vec2(0.0, t.y);
    vec2 back = on, ahead = on;
    float endBack = 0.0, endAhead = 0.0;
    bool doneBack = false, doneAhead = false;
    for (int i = 0; i < STEPS && !(doneBack && doneAhead); i++) {
        if (!doneBack) { back -= along * STEP[i]; endBack = At(back) - middle; doneBack = abs(endBack) >= steep; }
        if (!doneAhead) { ahead += along * STEP[i]; endAhead = At(ahead) - middle; doneAhead = abs(endAhead) >= steep; }
    }
    float farBack = level ? uv.x - back.x : uv.y - back.y, farAhead = level ? ahead.x - uv.x : ahead.y - uv.y;
    bool nearBack = farBack < farAhead;
    float over = 0.5 - min(farBack, farAhead) / (farBack + farAhead);
    if (((nearBack ? endBack : endAhead) < 0.0) == (m - middle < 0.0)) over = 0.0;

    // Single pixels that stand out are softened, too.
    float around = (2.0 * (n + s + w + e) + nw + ne + sw + se) / 12.0, alone = clamp(abs(around - m) / range, 0.0, 1.0);
    alone = alone * alone * (3.0 - 2.0 * alone);
    over = max(over, alone * alone * SUBPIXEL);
    return textureLod(u_Shown, uv + (level ? vec2(0.0, over * stepBy) : vec2(over * stepBy, 0.0)), 0.0).rgb;
}

vec3 SrgbToLinear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), c)); }

void main() {
    vec2 uv = gl_FragCoord.xy / vec2(textureSize(u_Shown, 0));
    vec3 color = pc.how.x > 0.5 ? Smoothed(uv) : textureLod(u_Shown, uv, 0.0).rgb;
    out_Color = vec4(pc.how.y > 0.5 ? SrgbToLinear(color) : color, 1.0);
}
