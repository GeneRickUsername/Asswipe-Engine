// What the player's body does to the picture (BodyView in C#): lost eyes, lost blood, pain and being knocked out.
//   eyes  x left, y right: how well they see; z how far past the middle one eye still sees, w how soft that ends
//   body  x blood lost, y knocked out, z pain (all 0 to 1), w the heartbeat (1 as it beats)
//   how   x how much color is left without blood, y how strong pain's red is
//   spot  what one who is knocked out sees: x half its width and y half its height (shares of the picture's height), z how bright it is

// How dark it is at uv without the right eye. The dark comes in from the right, and its edge curves around what is still seen.
float DarkRight(vec2 uv, vec4 eyes) {
    const float from = 0.25, tall = 0.62; // where the curve's middle is, and how tall it is
    float wide = 0.5 + eyes.z - from, soft = eyes.w / wide;
    return smoothstep(1.0 - soft, 1.0 + soft, length(vec2(max(uv.x - from, 0.0) / wide, (uv.y - 0.5) / tall)));
}

// All with both eyes, one side and the middle with one, nothing without.
float SeenBy(vec2 uv, vec4 eyes) {
    vec2 lost = 1.0 - eyes.xy;
    return (1.0 - lost.y * DarkRight(uv, eyes)) * (1.0 - lost.x * DarkRight(vec2(1.0 - uv.x, uv.y), eyes)) * (1.0 - lost.x * lost.y);
}

float VeinHash(vec3 p) {
    p = fract(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return fract((p.x + p.y) * p.z);
}

float VeinNoise(vec3 p) {
    vec3 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    vec2 o = vec2(0.0, 1.0);
    vec4 near = vec4(VeinHash(i), VeinHash(i + o.yxx), VeinHash(i + o.xyx), VeinHash(i + o.yyx));
    vec4 away = vec4(VeinHash(i + o.xxy), VeinHash(i + o.yxy), VeinHash(i + o.xyy), VeinHash(i + o.yyy));
    vec4 z = mix(near, away, f.z);
    vec2 y = mix(z.xy, z.zw, f.y);
    return mix(y.x, y.y, f.x);
}

// How much of a line there is where a noise passes its middle. wide: the line's width in pixels.
float VeinLine(float noise, float wide) {
    float off = abs(noise - 0.5) / max(length(vec2(dFdx(noise), dFdy(noise))), 1e-5);
    return (1.0 - smoothstep(wide * 0.4, wide, off)) * min(1.0, wide);
}

// Thin lines that run in from the edges and branch. from: the way from the middle, far: how far out (1 in the corners), tall: the picture's height in pixels.
float Veins(vec2 from, float far, float beat, float tall) {
    vec2 way = from / max(length(from), 1e-4);
    vec3 at = vec3(way * 6.0, far * 2.0);
    at += 0.8 * (vec3(VeinNoise(at * 1.7), VeinNoise(at * 1.7 + 19.0), VeinNoise(at * 1.7 + 47.0)) - 0.5);
    float wide = tall * 0.006 * smoothstep(0.5, 1.1, far) * (0.7 + 0.6 * beat);
    return max(VeinLine(VeinNoise(at), wide), 0.7 * VeinLine(VeinNoise(at * 2.3 + 7.0), wide * 0.6)) * smoothstep(0.5, 0.85, far);
}

// color: linear, 0 to 1. aspect: the picture's width over its height.
vec3 ThroughBody(vec3 color, vec2 uv, float aspect, vec4 eyes, vec4 body, vec4 how, vec4 spot) {
    vec2 from = uv - 0.5;
    float corner = length(from) * 1.41421;

    if (body.x > 0.0) {
        color = mix(vec3(dot(color, vec3(0.2126, 0.7152, 0.0722))), color, mix(1.0, how.x, body.x));
        color *= 1.0 - body.x * smoothstep(mix(0.9, 0.15, body.x), mix(1.3, 0.9, body.x), corner);
    }
    if (body.z > 0.0) {
        float red = body.z * how.y * smoothstep(0.4, 1.05, corner) * (0.6 + 0.4 * body.w);
        color = mix(color, vec3(0.20, 0.004, 0.004), clamp(red, 0.0, 1.0));
        color = mix(color, vec3(0.09, 0.0, 0.004), Veins(from * vec2(aspect, 1.0), corner, body.w, 1.0 / max(abs(dFdy(uv.y)), 1e-6)) * min(1.0, body.z * how.y * (0.7 + 0.5 * body.w)));
    }
    if (body.y > 0.0) {
        // It closes in on the spot in that shape, and opens again from there. Half way it is as dim as it gets.
        vec2 size = spot.xy * mix(9.0, 1.0, sqrt(body.y));
        float dark = smoothstep(0.3, 1.0, length(from * vec2(aspect, 1.0) / size));
        color *= (1.0 - dark * min(1.0, body.y * 3.0)) * mix(1.0, spot.z, min(1.0, body.y * 2.0));
    }
    return color * SeenBy(uv, eyes);
}
