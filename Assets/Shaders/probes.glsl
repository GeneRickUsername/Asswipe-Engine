// Light kept for whole spaces (KeptLightPass.cs): blocks of probes, each with the bounced light there as L1 spherical harmonics and, in
// the w of the four, how much of the sky it sees the same way. Declare KEPT_PROBES and KEPT_BLOCKS (set 0 bindings) before this.
const int KEPT_BLOCK_COUNT = 4;
const float KEPT_NEW = -2.0;    // in the first w: not traced yet
const float KEPT_BURIED = -1.0; // inside something solid

struct KeptBlock {
    vec4 origin; // xyz the first probe, w metres between them
    ivec4 dims;  // probes per axis, w the first one's number. x = 0: not in use
};
layout(std430, set = 0, binding = KEPT_PROBES) readonly buffer KeptProbes { vec4 u_Kept[]; };
layout(std430, set = 0, binding = KEPT_BLOCKS) readonly buffer KeptBlocks {
    vec4 skyLight;     // rgb the sky's radiance, a = 1 when open ground outside the blocks is lit by it
    KeptBlock blocks[KEPT_BLOCK_COUNT];
} u_KeptBlocks;

// What of the irradiance a convolved L1 function gives on a surface.
const vec4 KEPT_COSINE = vec4(0.886227, 1.023328, 1.023328, 1.023328);

vec3 KeptIrradiance(uint probe, vec3 n) {
    vec4 basis = KEPT_COSINE * vec4(1.0, n);
    vec4 light = u_Kept[probe * 4u] * basis.x + u_Kept[probe * 4u + 1u] * basis.y + u_Kept[probe * 4u + 2u] * basis.z + u_Kept[probe * 4u + 3u] * basis.w;
    return max(light.rgb, vec3(0.0)) + max(light.w, 0.0) * u_KeptBlocks.skyLight.rgb;
}

// The kept irradiance on a surface. False where no block has any yet. `outside` tells that no block is there at all, and `apart`
// how far apart the probes are of the block that is.
bool KeptLight(vec3 p, vec3 n, out vec3 irradiance, out bool outside, out float apart) {
    apart = 0.0;
    irradiance = vec3(0.0);
    outside = true;
    for (int i = 0; i < KEPT_BLOCK_COUNT; i++) {
        KeptBlock block = u_KeptBlocks.blocks[i];
        if (block.dims.x <= 0) continue;
        float spacing = block.origin.w;
        // Off the wall a little, so that the probes behind it count for less.
        vec3 f = (p + n * spacing * 0.5 - block.origin.xyz) / spacing;
        if (any(lessThan(f, vec3(-0.5))) || any(greaterThan(f, vec3(block.dims.xyz) - 0.5))) continue;
        outside = false;
        apart = spacing;
        f = clamp(f, vec3(0.0), vec3(block.dims.xyz - 1));
        ivec3 cell = ivec3(floor(f));
        vec3 w = f - vec3(cell);
        float total = 0.0;
        for (int c = 0; c < 8; c++) {
            ivec3 o = ivec3(c & 1, (c >> 1) & 1, c >> 2);
            ivec3 q = min(cell + o, block.dims.xyz - 1);
            uint probe = uint(block.dims.w + (q.z * block.dims.y + q.y) * block.dims.x + q.x);
            if (u_Kept[probe * 4u].w < 0.0) continue;
            vec3 share = mix(1.0 - w, w, vec3(o));
            vec3 toProbe = block.origin.xyz + vec3(q) * spacing - p;
            float facing = clamp(dot(normalize(toProbe + n * 1e-3), n) * 0.5 + 0.6, 0.05, 1.0);
            float weight = (share.x * share.y * share.z + 1e-4) * facing;
            irradiance += KeptIrradiance(probe, n) * weight;
            total += weight;
        }
        if (total <= 0.0) return false;
        irradiance /= total;
        return true;
    }
    return false;
}
