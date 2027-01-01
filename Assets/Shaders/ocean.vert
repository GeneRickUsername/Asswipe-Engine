#version 450

// The sea as rings round the point below the eye, close together there and wide apart at the horizon. There is no vertex buffer.
#include "ocean.glsl"

layout(push_constant) uniform PushConstants { mat4 viewProj; } pc;

layout(location = 0) out vec3 v_Offset; // where the water would be without waves, from the point below the eye
layout(location = 1) out vec3 v_Up;
layout(location = 2) out vec3 v_FromEye;
layout(location = 3) flat out uint v_Sea;
layout(location = 4) out float v_Crash; // real base-wave shoaling/crashing energy against terrain

const float TAU = 6.28318530718;

void main() {
    Sea sea = seas[gl_InstanceIndex];
    uint row = sea.grid.y + 1u;
    float ring = float(gl_VertexIndex / row), spoke = float(gl_VertexIndex % row), radius = sea.east.w;
    float high = max(abs(sea.up.w), 1.5), wide = asinh(radius * sea.north.w / high) / float(sea.grid.x);
    float far = high * sinh(ring * wide), angle = far / radius, turned = spoke / float(sea.grid.y) * TAU;
    vec3 way = sea.east.xyz * cos(turned) + sea.north.xyz * sin(turned);
    float half_ = sin(angle * 0.5);
    vec3 n = normalize(sea.up.xyz * cos(angle) + way * sin(angle));
    vec3 offset = way * radius * sin(angle) - sea.up.xyz * radius * 2.0 * half_ * half_;
    vec3 place = offset - sea.up.xyz * sea.up.w;
    float away = length(place);

    vec3 shift = vec3(0.0);
    float crash = 0.0;
    if (away < sea.look.y) {
        float depth = textureLod(u_Depth, n, 0.0).r, apart = max(far * TAU / float(sea.grid.y), wide * sqrt(high * high + far * far));
        vec3 weights = Sides(n), u, v;

        // Track the un-damped base swell/mid waves near shore so shallow water can exaggerate & crash them instead of killing them.
        float shoalBand = smoothstep(-0.35, 0.25, depth) * (1.0 - smoothstep(2.2, 6.5, depth));
        float swellH = 0.0;
        vec3 swellHoriz = vec3(0.0);
        float farFade = 1.0 - smoothstep(sea.look.y * 0.5, sea.look.y, away);

        for (int side = 0; side < 3; side++) {
            if (weights[side] <= 0.0) continue;
            Axes(side, n, u, v);
            for (int c = 0; c < 3; c++) {
                // Waves that no longer fit between two points are left to the normals.
                float level = log2(max(apart * POINTS / sea.tile[c].w, 1.0));
                vec3 raw = textureLod(u_Shift, vec3(InTile(sea, c, side, offset, u, v), float(c)), level).xyz * weights[side];
                float k = Kept(sea, c, depth, away);
                vec3 wave = raw * k;
                vec3 along = (u * wave.x + v * wave.z) * sea.look.x;
                shift += along - n * dot(along, n) + n * wave.y;

                // Keep base swell & mid-wave energy (c = 0, 1) entering shallow water so they steepen & break on the terrain.
                if (shoalBand > 0.001 && c < 2) {
                    vec3 rawAlong = u * raw.x + v * raw.z;
                    rawAlong -= n * dot(rawAlong, n);
                    float w = (c == 0) ? 0.75 : 0.45;
                    swellH += raw.y * w * farFade;
                    swellHoriz += rawAlong * w * farFade;
                }
            }
        }

        // Shallow-water shoaling & terrain crash driven strictly by the real incoming FFT base waves (clamped so triangles never fold!).
        if (shoalBand > 0.001) {
            // Smooth central-difference depth gradient spanning cubemap texels -> zero blocky shoreDir jumps!
            float eps = max(8.0, radius * 0.004) / max(radius, 1.0);
            vec3 t1 = normalize(abs(n.y) < 0.9 ? cross(n, vec3(0.0, 1.0, 0.0)) : cross(n, vec3(1.0, 0.0, 0.0)));
            vec3 t2 = cross(n, t1);
            float d1p = textureLod(u_Depth, normalize(n + t1 * eps), 0.0).r;
            float d1m = textureLod(u_Depth, normalize(n - t1 * eps), 0.0).r;
            float d2p = textureLod(u_Depth, normalize(n + t2 * eps), 0.0).r;
            float d2m = textureLod(u_Depth, normalize(n - t2 * eps), 0.0).r;
            vec3 gradD = t1 * (d1p - d1m) + t2 * (d2p - d2m);
            float gLen = length(gradD);
            vec3 shoreDir = gLen > 1e-4 ? -gradD / gLen : vec3(0.0);

            // Positive crest of the real incoming base wave (smoothly capped so coarse rings never fold/self-intersect).
            float crest = clamp(swellH, 0.0, 1.0);
            float steepCrest = pow(crest, 1.45);
            float shorePush = clamp(dot(swellHoriz, shoreDir), 0.0, 1.0);

            float breakerZone = smoothstep(0.25, 1.3, depth) * (1.0 - smoothstep(2.2, 5.5, depth));
            float runupZone = smoothstep(-0.25, 0.15, depth) * (1.0 - smoothstep(0.7, 1.8, depth));

            // Keep horizontal/vertical shoaling displacement safely below grid spacing so triangles stay smooth & non-overlapping!
            float maxHoriz = min(0.38, apart * 0.30);
            float vertPush = min(0.42, (steepCrest * 0.38 * breakerZone + crest * 0.16 * runupZone));
            float horizPush = min(maxHoriz, (steepCrest * 0.30 + shorePush * 0.25) * breakerZone + (crest * 0.20 + shorePush * 0.18) * runupZone);
            shift += n * vertPush + shoreDir * horizPush;

            // Organic crash foam energy (avoids saturating whole coarse triangles to solid white snow!)
            crash = clamp((steepCrest * 0.65 + shorePush * 0.45) * (breakerZone * 0.75 + runupZone * 0.85), 0.0, 0.82);
        }
    }
    v_Offset = offset;
    v_Up = n;
    v_FromEye = place + shift;
    v_Sea = gl_InstanceIndex;
    v_Crash = crash;
    gl_Position = pc.viewProj * vec4(Turn(sea.turn, v_FromEye), 1.0);
}
