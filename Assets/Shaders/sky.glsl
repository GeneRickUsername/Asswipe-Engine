// Declare SKY_PARAMS, SKY_TRANSMITTANCE and SKY_VIEW (set 0 bindings) before this.
// The planet's sky (AtmospherePass.cs, atmosphere.comp: keep the uv mappings in step). sunLight.a = 0: no air.
struct SkyBody {
    vec4 place;     // xyz from the camera, w radius (thousands of km)
    vec4 color;     // rgb, w: 0 lit by the sun, 1 a star, 2 the one we stand on
    vec4 turned;    // from its own axes to the world's
};
layout(std430, set = 0, binding = SKY_PARAMS) readonly buffer AtmosphereParams {
    vec4 camera;    // xyz camera from the planet centre, w sea level radius
    vec4 rayleigh;
    vec4 mie;
    vec4 sun;       // xyz direction to the sun, w top of the air (radius)
    vec4 sunLight;  // rgb sunlight above the air, a = enabled
    vec4 quality;   // x sky view width, y height, w how many times brighter than its light on us the sun itself is
    vec4 centre;    // xyz planet centre
    vec4 toStars;   // the turn from the world's axes to those of the stars
    vec4 spaceLight; // rgb sunlight here, without air
    vec4 space;     // x bodies, y how bright the stars are, z glint of far planets, w = enabled
    SkyBody bodies[16];
} u_Air;
layout(std430, set = 0, binding = SKY_TRANSMITTANCE) readonly buffer AtmosphereTransmittance { vec4 u_Transmittance[]; };
layout(std430, set = 0, binding = SKY_VIEW) readonly buffer AtmosphereSky { vec4 u_Sky[]; };

// =============================================================================
// ATMOSPHERE
// =============================================================================
const float PI = 3.14159265359;
const float SUN_RADIUS = 0.00465; // the sun's angular radius (radians)

// Sunlight left after the air, seen from radius r toward a direction mu (cosine from straight up); 0 behind the planet.
vec3 SunThroughAir(float r, float mu) {
    float ground = u_Air.centre.w, top = u_Air.sun.w;
    r = max(r, ground + 1.0);
    // The planet's edge, softened by the width of the sun.
    float horizon = -sqrt(max(0.0, (r - ground) * (r + ground))) / r;
    float visible = smoothstep(horizon - SUN_RADIUS, horizon + SUN_RADIUS, mu);
    if (visible <= 0.0) return vec3(0.0);
    mu = max(mu, horizon);
    if (r > top) {
        // Seen from above the air: move to where the ray enters it, if it does.
        float disc = r * r * (mu * mu - 1.0) + top * top;
        if (mu >= 0.0 || disc <= 0.0) return vec3(visible);
        float t = -r * mu - sqrt(disc);
        mu = (r * mu + t) / top;
        r = top;
    }
    float H = sqrt(max(0.0, (top - ground) * (top + ground)));
    float rho = sqrt(max(0.0, (r - ground) * (r + ground)));
    float d = max(0.0, -r * mu + sqrt(max(0.0, r * r * (mu * mu - 1.0) + top * top)));
    float dMin = top - r, dMax = rho + H;
    ivec2 size = ivec2(256, 64);
    vec2 f = clamp(vec2((d - dMin) / max(dMax - dMin, 1e-3), rho / max(H, 1e-3)), 0.0, 1.0) * vec2(size - 1);
    ivec2 a = ivec2(f), b = min(a + 1, size - 1);
    vec2 w = f - vec2(a);
    vec3 low = mix(u_Transmittance[a.y * size.x + a.x].rgb, u_Transmittance[a.y * size.x + b.x].rgb, w.x);
    vec3 high = mix(u_Transmittance[b.y * size.x + a.x].rgb, u_Transmittance[b.y * size.x + b.x].rgb, w.x);
    return mix(low, high, w.y) * visible;
}

// =============================================================================
// STARS, PLANETS AND MOONS
// =============================================================================
vec3 Turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

uvec3 Shuffle(uvec3 v) {
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}
vec3 Random(ivec3 cell) { return vec3(Shuffle(uvec3(cell + 32768))) / 4294967295.0; }

// Smooth patches, for the face of a moon.
float Patches(vec3 p) {
    ivec3 cell = ivec3(floor(p));
    vec3 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float sum = 0.0;
    for (int i = 0; i < 8; i++) {
        ivec3 corner = ivec3(i & 1, (i >> 1) & 1, i >> 2);
        vec3 w = mix(1.0 - f, f, vec3(corner));
        sum += Random(cell + corner).x * w.x * w.y * w.z;
    }
    return sum;
}

// One star or none in every cell of a grid on a cube around us, drawn as wide as a pixel. More of them along the galaxy.
vec3 Stars(vec3 dir, float pixel) {
    const float CELLS = 72.0;
    dir = Turn(u_Air.toStars, dir);
    vec3 side = abs(dir);
    int face = side.x >= side.y && side.x >= side.z ? 0 : side.y >= side.z ? 1 : 2;
    float depth = dir[face];
    vec2 at = vec2(dir[(face + 1) % 3], dir[(face + 2) % 3]) / abs(depth);
    ivec2 cell = ivec2(floor((at * 0.5 + 0.5) * CELLS));
    ivec3 id = ivec3(cell, face * 2 + (depth > 0.0 ? 1 : 0));
    vec3 roll = Random(id), look = Random(id + ivec3(977, 353, 100));
    float band = dir.x * -0.868 + dir.y * 0.497;
    if (roll.z > 0.16 + 0.5 * exp(-band * band * 14.0)) return vec3(0.0);
    vec2 where = ((vec2(cell) + 0.12 + 0.76 * roll.xy) / CELLS) * 2.0 - 1.0;
    vec3 star;
    star[face] = sign(depth); star[(face + 1) % 3] = where.x; star[(face + 2) % 3] = where.y;
    float off = length(normalize(star) - dir) / max(pixel, 1e-6);
    if (off > 3.0) return vec3(0.0);
    float bright = 0.03 + 1.6 * pow(look.x, 9.0);
    vec3 tint = mix(vec3(1.0, 0.72, 0.5), vec3(0.68, 0.8, 1.0), look.y);
    return mix(tint, vec3(1.0), 0.45) * (bright * exp(-off * off * 1.4)) * u_Air.space.y;
}

// How much of a star still shows with a ball in the way (SkySight.Unblocked).
float Unblocked(vec3 star, float starRadius, vec3 blocker, float radius) {
    float distance = length(blocker);
    if (distance <= radius) return 0.0;
    vec3 toward = blocker / distance;
    if (dot(toward, star) <= 0.0) return 1.0;
    float apart = asin(min(1.0, length(cross(toward, star)))), wide = asin(radius / distance);
    float shows = clamp((apart - abs(wide - starRadius)) / (2.0 * min(wide, starRadius)), 0.0, 1.0);
    float most = min(1.0, wide * wide / (starRadius * starRadius));
    return 1.0 - most * (1.0 - shows * shows * (3.0 - 2.0 * shows));
}

// The nearest body along a ray: its light, and how much of the pixel it fills. Far planets are smaller than a pixel, so
// they are drawn a pixel wide and glint; that part fades by day as the stars do.
vec4 SpaceBodies(vec3 dir, float pixel, float night) {
    vec4 found = vec4(0.0);
    int count = int(u_Air.space.x), sun = -1;
    float nearest = 1e30;
    for (int i = 0; i < count; i++) if (u_Air.bodies[i].color.w == 1.0) sun = i;
    for (int i = 0; i < count; i++) {
        SkyBody body = u_Air.bodies[i];
        float distance = length(body.place.xyz);
        if (body.color.w == 2.0 || distance >= nearest) continue;
        vec3 toward = body.place.xyz / distance;
        float size = body.place.w / distance, along = dot(dir, toward);
        vec3 aside = dir - toward * along;
        float off = length(aside), drawn = max(size, pixel * 0.7);
        if (along <= 0.0 || off > drawn + pixel) continue;
        float fills = 1.0 - smoothstep(drawn - pixel * 0.5, drawn + pixel * 0.5, off);
        if (body.color.w == 1.0) { found = vec4(body.color.rgb * u_Air.spaceLight.rgb * u_Air.quality.w, fills); nearest = distance; continue; }

        vec3 toSun = sun < 0 ? vec3(0.0) : u_Air.bodies[sun].place.xyz - body.place.xyz;
        float far = max(length(toSun), 1e-6);
        toSun /= far;
        // Sunlight gets weaker with the distance to the sun; ours is what it is here.
        float near = sun < 0 ? 0.0 : length(u_Air.bodies[sun].place.xyz) / far;
        vec3 light = body.color.rgb * u_Air.spaceLight.rgb / PI * near * near;
        if (size < pixel * 0.7) {
            float lit = 0.5 + 0.5 * dot(toSun, -toward), share = size / drawn;
            found = vec4(light * lit * share * share * u_Air.space.z * night, 0.0);
            found.rgb *= fills;
        } else {
            vec3 normal = aside / size;
            normal -= toward * sqrt(max(0.0, 1.0 - dot(normal, normal)));
            normal = normalize(normal);
            float shine = max(dot(normal, toSun), 0.0);
            float starRadius = sun < 0 ? 0.0 : u_Air.bodies[sun].place.w / far;
            for (int k = 0; k < count && shine > 0.0; k++)
                if (k != i && k != sun) shine *= Unblocked(toSun, starRadius, u_Air.bodies[k].place.xyz - body.place.xyz - normal * body.place.w, u_Air.bodies[k].place.w);
            vec3 own = Turn(vec4(-body.turned.xyz, body.turned.w), normal);
            float patches = Patches(own * 2.1 + 7.0) * 0.6 + Patches(own * 5.3) * 0.28 + Patches(own * 13.0) * 0.12;
            found = vec4(light * shine * mix(0.55, 1.35, smoothstep(0.32, 0.68, patches)), fills);
        }
        nearest = distance;
    }
    return found;
}

// Sky along a view ray, including the atmospheric limb seen from space.
// Everything beyond the air is behind what the air itself adds.
vec3 SkyRadiance(vec3 viewDir, float pixel) {
    bool air = u_Air.sunLight.a > 0.5, space = u_Air.space.w > 0.5;
    if (!air) {
        vec4 body = SpaceBodies(viewDir, pixel, 1.0);
        return body.rgb * (body.a > 0.0 ? body.a : 1.0) + Stars(viewDir, pixel) * (1.0 - body.a);
    }

    float ground = u_Air.centre.w, top = u_Air.sun.w;
    float r = max(length(u_Air.camera.xyz), ground + 0.5);
    vec3 up = normalize(u_Air.camera.xyz);
    float mu = clamp(dot(viewDir, up), -1.0, 1.0);
    vec3 sky = vec3(0.0);
    // The cross product retains precision for a small distant disc.
    float impact = r * length(cross(viewDir, up));
    if (r <= top || (mu < 0.0 && impact < top)) {
        float sampleR = min(r, top);
        float sampleMu = r <= top ? mu : -sqrt(max(0.0, (top - impact) * (top + impact))) / top;
        float beta = acos(clamp(sqrt(max(0.0, (sampleR - ground) * (sampleR + ground))) / sampleR, 0.0, 1.0));
        float horizon = PI - beta;
        float zenith = acos(clamp(sampleMu, -1.0, 1.0));
        float v = zenith < horizon
            ? (1.0 - sqrt(max(0.0, 1.0 - zenith / horizon))) * 0.5
            : sqrt(clamp((zenith - horizon) / max(beta, 1e-4), 0.0, 1.0)) * 0.5 + 0.5;
        // Compass angle between the view and the sun.
        vec3 flatView = viewDir - up * mu;
        vec3 flatSun = u_Air.sun.xyz - up * dot(u_Air.sun.xyz, up);
        float lengths = length(flatView) * length(flatSun);
        float azimuth = lengths > 1e-6 ? acos(clamp(dot(flatView, flatSun) / lengths, -1.0, 1.0)) : 0.0;
        float x = sqrt(azimuth / PI);

        ivec2 size = ivec2(u_Air.quality.xy);
        vec2 f = clamp(vec2(x, v), 0.0, 1.0) * vec2(size - 1);
        ivec2 a = ivec2(f), b = min(a + 1, size - 1);
        vec2 w = f - vec2(a);
        vec3 low = mix(u_Sky[a.y * size.x + a.x].rgb, u_Sky[a.y * size.x + b.x].rgb, w.x);
        vec3 high = mix(u_Sky[b.y * size.x + a.x].rgb, u_Sky[b.y * size.x + b.x].rgb, w.x);
        sky = mix(low, high, w.y) * u_Air.sunLight.rgb;
    }
    float angle = length(viewDir - u_Air.sun.xyz);
    float disc = 1.0 - smoothstep(SUN_RADIUS * 0.85, SUN_RADIUS * 1.15, angle);
    vec3 through = disc > 0.0 || space ? SunThroughAir(r, mu) : vec3(0.0);
    vec3 beyond = space ? vec3(0.0) : disc * u_Air.sunLight.rgb * u_Air.quality.w; // the sun is one of the bodies
    if (space) {
        // Bright sky drowns out stars.
        float night = exp(-dot(sky, vec3(0.2126, 0.7152, 0.0722)) * 60.0);
        vec4 body = SpaceBodies(viewDir, pixel, night);
        beyond = body.rgb * (body.a > 0.0 ? body.a : 1.0) + Stars(viewDir, pixel) * ((1.0 - body.a) * night);
    }
    return sky + beyond * through;
}

// =============================================================================
// AERIAL PERSPECTIVE, GLOBAL PLANETARY CLOUD DECK & CLOUD SHADOWS
// =============================================================================
// Planet-local unit direction for latitude-aligned weather belts (uses the home body's rotation when available).
vec3 PlanetLocalDir(vec3 worldUnitDir) {
    int count = int(u_Air.space.x);
    for (int i = 0; i < count; i++) {
        if (u_Air.bodies[i].color.w > 1.5) {
            vec4 q = u_Air.bodies[i].turned;
            return normalize(Turn(vec4(-q.xyz, q.w), worldUnitDir));
        }
    }
    return worldUnitDir;
}

// Climate-aligned procedural planetary cloud density [0..1] on unit sphere:
// equatorial ITCZ band, subtropical clear desert belts, and domain-warped mid-latitude cyclonic storm swirls!
float PlanetCloudDensity(vec3 worldUnitDir) {
    vec3 d = PlanetLocalDir(worldUnitDir);
    float absLat = abs(d.y);
    // Zonal climate moisture modulation: lush ITCZ & mid-latitude storms, clearer subtropical desert belts
    float itcz   = exp(-pow(absLat / 0.17, 2.0)) * 0.22;
    float drySub = exp(-pow((absLat - 0.36) / 0.14, 2.0)) * 0.18;
    float storms = exp(-pow((absLat - 0.68) / 0.22, 2.0)) * 0.24;
    float latBias = itcz + storms - drySub;

    // Coriolis trade-wind & cyclone swirl warp (cheap domain warp + wispy high-freq erosion!)
    float swirlAngle = sin(d.y * 9.5) * 0.34 + (Patches(d * 3.1 + vec3(4.2, 1.7, 8.9)) - 0.5) * 0.58;
    vec3 zonal = vec3(-d.z, 0.0, d.x);
    vec3 p = normalize(d + zonal * swirlAngle + vec3(0.0, (Patches(d * 2.4 + vec3(9.1, 2.3, 1.5)) - 0.5) * 0.18, 0.0));

    float n1 = Patches(p * 3.6 + vec3(11.3, 5.7, 2.1));
    float n2 = Patches(p * 9.8 + vec3(3.1, 14.2, 7.9));
    float n3 = Patches(p * 23.0 + vec3(19.4, 2.8, 12.6));
    float n4 = Patches(p * 52.0 + vec3(6.7, 21.3, 4.4));
    float fbm = n1 * 0.48 + n2 * 0.27 + n3 * 0.15 + n4 * 0.10 + latBias;
    // Crisper wispy cloud edges so continents & mountain chains read vividly between dramatic storm bands
    return smoothstep(0.555, 0.805, fbm);
}

// Ray-sphere intersection from origin `o` along unit `d` against sphere radius `R`; returns (tNear, tFar), tFar < 0 if miss.
vec2 SphereHit(vec3 o, vec3 d, float R) {
    float b = dot(o, d);
    float c = dot(o, o) - R * R;
    float h = b * b - c;
    if (h < 0.0) return vec2(-1.0);
    h = sqrt(h);
    return vec2(-b - h, -b + h);
}

// Applies physical Rayleigh/Mie aerial perspective (transmittance + in-scattering) and a high-altitude planetary cloud
// deck with soft cloud shadows onto every lit surface pixel (0 extra passes; seamless from ground -> aircraft -> orbit!).
vec3 ApplyAerialPerspectiveAndClouds(vec3 surfColor, vec3 fromCamera, float distToCam) {
    if (u_Air.sunLight.a <= 0.5 || distToCam <= 1.0) return surfColor;

    float seaR   = u_Air.camera.w;
    float topR   = u_Air.sun.w;
    float scaleR = max(u_Air.rayleigh.w, 1.0);
    float scaleM = max(u_Air.mie.z, 1.0);
    vec3 camP    = u_Air.camera.xyz;
    vec3 rayDir  = fromCamera / distToCam;
    vec3 sunDir  = u_Air.sun.xyz;
    vec3 surfP   = camP + fromCamera;
    float surfR  = length(surfP);
    vec3 surfDir = surfP / max(surfR, 1.0);

    // 1. Soft global cloud shadows on sunlit terrain/ocean (visible from aircraft & orbit; gently fades in past 120 m)
    float rCloud = seaR + scaleR * 0.42;
    float camR = length(camP);
    float shadowVis = smoothstep(120.0, 900.0, distToCam);
    if (shadowVis > 0.005 && surfR < rCloud) {
        float sunMuSurf = dot(surfDir, sunDir);
        if (sunMuSurf > 0.02) {
            vec2 shHit = SphereHit(surfP, sunDir, rCloud);
            if (shHit.y > 0.0) {
                vec3 shDir = normalize(surfP + sunDir * shHit.y);
                float shCov = PlanetCloudDensity(shDir);
                surfColor *= mix(1.0, 0.56, shCov * shadowVis * smoothstep(0.02, 0.22, sunMuSurf));
            }
        }
    }

    // 2. Planetary cloud deck composite when ray crosses the cloud shell between camera and surface (aerial / orbital views)
    vec3 col = surfColor;
    float cloudVis = smoothstep(180.0, 1200.0, distToCam) * smoothstep(0.0, scaleR * 0.14, abs(camR - rCloud));
    if (cloudVis > 0.005) {
        vec2 cHit = SphereHit(camP, rayDir, rCloud);
        float tCloud = (cHit.x > 0.0 && cHit.x < distToCam) ? cHit.x : ((cHit.y > 0.0 && cHit.y < distToCam) ? cHit.y : -1.0);
        if (tCloud > 0.0) {
            vec3 cPos = camP + rayDir * tCloud;
            vec3 cDir = cPos / rCloud;
            float cov = PlanetCloudDensity(cDir) * cloudVis;
            if (cov > 0.005) {
                float sunMuC = dot(cDir, sunDir);
                vec3 sunTransC = SunThroughAir(rCloud, sunMuC);
                // Crisp sunlit silver-white cloud tops + subtle limb/forward sheen + soft blue sky-fill on shadowed cloud backs
                float wrapNdl = clamp((sunMuC + 0.14) / 1.14, 0.0, 1.0);
                float fwdSheen = pow(max(dot(rayDir, sunDir), 0.0), 6.0) * 0.28;
                vec3 cloudLit = (u_Air.sunLight.rgb / PI) * sunTransC * (wrapNdl * 0.88 + fwdSheen) * 0.92
                              + vec3(0.025, 0.048, 0.095) * (0.25 + 0.75 * smoothstep(-0.18, 0.25, sunMuC));
                // Attenuate surface below clouds, then composite opaque billowing cloud tops cleanly
                col = mix(col, cloudLit, clamp(cov * 0.92, 0.0, 0.94));
            }
        }
    }

    // 3. Fast 3-tap Hillaire physical aerial perspective (transmittance + Rayleigh & Mie in-scattering)
    vec2 atmHit = SphereHit(camP, rayDir, topR);
    if (atmHit.y <= 0.0) return col;
    float t0 = max(atmHit.x, 0.0);
    float t1 = min(atmHit.y, distToCam);
    if (t1 <= t0 + 1.0) return col;

    float cosSun = dot(rayDir, sunDir);
    float phaseR = 3.0 / (16.0 * PI) * (1.0 + cosSun * cosSun);
    float g = u_Air.mie.w;
    float phaseM = 3.0 / (8.0 * PI) * (1.0 - g * g) * (1.0 + cosSun * cosSun)
        / ((2.0 + g * g) * pow(max(1.0 + g * g - 2.0 * g * cosSun, 1e-4), 1.5));

    const int STEPS = 3;
    float dt = (t1 - t0) / float(STEPS);
    vec3 through = vec3(1.0);
    vec3 inScatter = vec3(0.0);
    for (int i = 0; i < STEPS; i++) {
        float t = t0 + (float(i) + 0.5) * dt;
        vec3 pos = camP + rayDir * t;
        float pr = length(pos);
        float h = max(pr - seaR, 0.0);
        vec3 rayleigh = u_Air.rayleigh.xyz * exp(-h / scaleR);
        float mieDens = exp(-h / scaleM);
        float mieS = u_Air.mie.x * mieDens;
        vec3 ext = rayleigh + vec3(u_Air.mie.y * mieDens);
        float localSunMu = dot(pos / max(pr, 1.0), sunDir);
        vec3 sunT = SunThroughAir(pr, localSunMu);
        // Single scatter + gentle isotropic multi-scatter fill so shaded horizons & limbs glow realistically
        vec3 multiFill = vec3(0.055) * smoothstep(-0.22, 0.35, localSunMu);
        vec3 source = (rayleigh * phaseR + vec3(mieS * phaseM)) * sunT + (rayleigh + vec3(mieS)) * multiFill;
        vec3 stepT = exp(-ext * dt);
        inScatter += through * source * (vec3(1.0) - stepT) / max(ext, vec3(1e-20));
        through *= stepT;
    }

    return col * through + inScatter * u_Air.sunLight.rgb;
}
