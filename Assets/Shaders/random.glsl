// Random numbers from whole ones (pcg3d, Jarzynski and Olano 2020).
uvec3 Scramble(uvec3 v) {
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}
vec3 RandomOf(uvec3 v) { return vec3(Scramble(v) >> 8u) / 16777216.0; }
