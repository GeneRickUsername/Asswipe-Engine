// The sea of a planet, seen from one point (OceanSurface.cs). Everything is along the planet's axes and measured from the point of the sea that is
// right below (or above) the eye, which keeps floats fine on a planet of any size.
struct Sea {
    vec4 up;         // from the planet's middle to the eye; w how high the eye is over the sea (m)
    vec4 east;       // w the radius of the sea (m)
    vec4 north;      // w how far round the planet it is drawn (radians)
    vec4 turn;       // from the planet's axes to the world's
    vec4 tile[3];    // for each size of waves how many tiles the point below the eye is from the planet's middle, less whole ones; w how wide one is (m)
    vec4 cascade[3]; // x the usual wave (radians per metre), y variance of the slope; z of the first: ground this far over the sea (m) has none below it, of the second: seconds, of the third: how much foam a current of 1 m/s carries along
    vec4 look;       // x choppiness, y how far waves are drawn (m), z roughness without waves, w depth that hides most of the bottom (m)
    vec4 deep;       // rgb, w squeezed to this share it begins to foam
    vec4 shallow;    // rgb, w and here it is all foam
    uvec4 grid;      // rings and spokes, z 1 when it is seen through (sea.comp)
};
layout(std430, set = 0, binding = 0) readonly buffer Seas { Sea seas[]; };
layout(set = 0, binding = 1) uniform sampler2DArray u_Shift; // ocean_fft.comp
layout(set = 0, binding = 2) uniform sampler2DArray u_Slope;
layout(set = 0, binding = 3) uniform samplerCube u_Depth;    // of the water (m), below 0 on land
layout(set = 0, binding = 4) uniform samplerCube u_Flow;     // where currents go (m/s, SeaFlow.cs)
layout(set = 0, binding = 5) uniform sampler2D u_LocalSea;   // local 128x128 shallow-water wake/churn/wetness (LocalFluidPass)
layout(set = 0, binding = 6) uniform sampler2D u_LocalWind;  // local 128x128 advected wind & gusts (LocalFluidPass)
layout(std140, set = 0, binding = 7) uniform LocalFluidParams {
    vec4 seaAnchorAndSize;   // xyz = anchor planet-local, w = seaSpanMeters (64.0)
    vec4 windAnchorAndSize;  // xyz = anchor planet-local, w = windSpanMeters (160.0)
    vec4 tanU;               // xyz = +U tangent, w = seaLevelRadius
    vec4 tanV;               // xyz = +V tangent, w = timeSeconds
    vec4 upAndActive;        // xyz = anchor unit up, w = activeFlag
    vec4 baseWind;           // xy = prevailing wind (u, v), z = windSpeed, w = dt
    vec4 scrollAndSubstep;
    vec4 planetInfo;         // x = planetRadius, y = relief, z = seaLevelRatio, w = impulseCount
} u_Fluid;

// Curved-planet UV lookup into the camera-centered local sea/wind grid (millimetre-exact on any planet radius!).
bool LocalSeaUv(vec3 n, float seaRadius, out vec2 uv, out float fade) {
    uv = vec2(0.0);
    fade = 0.0;
    float fluidActive = u_Fluid.upAndActive.w;
    float seaSpan = u_Fluid.seaAnchorAndSize.w;
    if (fluidActive < 0.5 || seaSpan < 1.0) return false;
    vec3 rel = n * seaRadius - u_Fluid.seaAnchorAndSize.xyz;
    uv = vec2(dot(rel, u_Fluid.tanU.xyz), dot(rel, u_Fluid.tanV.xyz)) / seaSpan + 0.5;
    if (uv.x <= 0.01 || uv.x >= 0.99 || uv.y <= 0.01 || uv.y >= 0.99) return false;
    float edge = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
    fade = smoothstep(0.01, 0.14, edge);
    return fade > 0.001;
}

bool LocalWindUv(vec3 n, float seaRadius, out vec2 uv, out float fade) {
    uv = vec2(0.0);
    fade = 0.0;
    float fluidActive = u_Fluid.upAndActive.w;
    float windSpan = u_Fluid.windAnchorAndSize.w;
    if (fluidActive < 0.5 || windSpan < 1.0) return false;
    vec3 rel = n * seaRadius - u_Fluid.windAnchorAndSize.xyz;
    uv = vec2(dot(rel, u_Fluid.tanU.xyz), dot(rel, u_Fluid.tanV.xyz)) / windSpan + 0.5;
    if (uv.x <= 0.01 || uv.x >= 0.99 || uv.y <= 0.01 || uv.y >= 0.99) return false;
    float edge = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
    fade = smoothstep(0.01, 0.14, edge);
    return fade > 0.001;
}

const float POINTS = 256.0; // of a tile

vec3 Turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }

// The flat tiles are put on the ball from three sides and blended where two meet. Waves of two sides have nothing to do with each other, so
// it is the squares of the weights that add up to 1, or the sea would be calmer in between.
vec3 Sides(vec3 n) {
    vec3 w = max(abs(n) - 0.4, 0.0);
    w *= w;
    return w / length(w);
}

// The axes of a side's tiles. The first goes east round the planet, so that the waves do.
void Axes(int side, vec3 n, out vec3 u, out vec3 v) {
    if (side == 0) { u = vec3(0.0, 0.0, n.x < 0.0 ? -1.0 : 1.0); v = vec3(0.0, 1.0, 0.0); }
    else if (side == 1) { u = vec3(1.0, 0.0, 0.0); v = vec3(0.0, 0.0, 1.0); }
    else { u = vec3(n.z < 0.0 ? 1.0 : -1.0, 0.0, 0.0); v = vec3(0.0, 1.0, 0.0); }
}

// Two sides would show the same waves mirrored where they meet, but for the shift.
vec2 InTile(Sea sea, int cascade, int side, vec3 offset, vec3 u, vec3 v) {
    vec3 at = sea.tile[cascade].xyz + offset / sea.tile[cascade].w;
    return vec2(dot(at, u), dot(at, v)) + vec2(0.37, 0.61) * float(side) + 0.5 / POINTS;
}

// How much is left of the waves: less in shallow water, the long ones first, and none far away.
float Kept(Sea sea, int cascade, float depth, float away) {
    return tanh(sea.cascade[cascade].x * max(depth, 0.0)) * (1.0 - smoothstep(sea.look.y * 0.5, sea.look.y, away));
}
