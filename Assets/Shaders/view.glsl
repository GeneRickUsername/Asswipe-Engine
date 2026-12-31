// What the effects after the lighting know of the camera (EffectView.cs). Declare VIEW (a set 0 binding) before this.
layout(std430, set = 0, binding = VIEW) readonly buffer EffectView {
    mat4 invViewProj; // from the picture to places measured from the camera
    mat4 viewProj;    // and back
    vec4 camera;   // xyz where it is, w exposure
    vec4 forward;  // xyz, w pixels of the picture that are 1 m wide at 1 m
    vec4 ambient;  // rgb where no bounced light is known, w = 1 when the scene may be traced
    vec4 sun;      // rgb what the air leaves of the sunlight, w = 1 when there is bounced light
    vec4 reflect_; // x rougher than this isn't traced, y how far rays go (m), z how strong, w = 1 when rays are on
    vec4 halo;     // x light that a metre of air throws at the camera, y seconds, z how many pieces of glass light gets through, w unused
    vec4 focus;    // x sharp from (m), y to (m), z most blur behind (share of the picture's height), w most in front
    vec4 murk;     // rgb the light of the murk right under the surface, w how much of it a metre adds
    vec4 absorbs;  // rgb what a metre of water takes, w how wet the lens is
    vec4 up;       // xyz away from the planet, w how high the camera is over the water (m)
    vec4 drops;    // x how much is left of the sheet of water that runs off the lens, y how much drops bend, z how many fit in the picture's height, w how far the sheet ran (heights)
    vec4 runs;     // xy the way gravity pulls water across the picture (one long, down is +y), zw unused
    vec4 running[24]; // drops that run (LensDrops.cs): xy where one is, zw the end of its trail, in heights of the picture from the top left
} u_View;

vec3 ViewPlace(vec2 uv, float depth) {
    vec4 at = u_View.invViewProj * vec4(uv * 2.0 - 1.0, depth, 1.0);
    return at.xyz / at.w + u_View.camera.xyz;
}
