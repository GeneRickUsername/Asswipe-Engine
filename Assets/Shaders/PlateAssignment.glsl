#version 450

layout(local_size_x = 64, local_size_y = 1, local_size_z = 1) in;

struct TectonicPoint {
    vec3 position;
    float _pad0;      // Dummy pad to force velocity to byte 16
    vec3 velocity;
    float baseHeight;
};

struct PlateCell {
    vec3 position;
    float _pad0;      // Dummy pad to force velocity to byte 16
    vec3 velocity;
    float baseHeight;
    int plateId;
    float boundaryDist;
    vec2 _pad1;       // Dummy pad to round total struct size up to 48 bytes
};

layout(std430, set = 0, binding = 0) readonly buffer TectonicBuffer {
    TectonicPoint u_TectonicPoints[];
};

layout(std430, set = 0, binding = 1) buffer CellBuffer {
    PlateCell u_PlateCells[];
};

layout(push_constant) uniform ComputePushConstants {
    uint width;
    uint height;
    float waterLevelRatio;
    uint numPlates;
    uint numCells;
} u_Params;

void main() {
    uint cellIdx = gl_GlobalInvocationID.x;
    if (cellIdx >= u_Params.numCells) return;

    vec3 cellPos = u_PlateCells[cellIdx].position;

    float minDist1 = 1e10;
    float minDist2 = 1e10;
    uint bestPlate1 = 0u;

    for (uint i = 0u; i < u_Params.numPlates; i++) {
        float dist = distance(cellPos, u_TectonicPoints[i].position);
        if (dist < minDist1) {
            minDist2 = minDist1;
            minDist1 = dist;
            bestPlate1 = i;
        } else if (dist < minDist2) {
            minDist2 = dist;
        }
    }

    TectonicPoint parentPlate = u_TectonicPoints[bestPlate1];

    u_PlateCells[cellIdx].position = cellPos;
    u_PlateCells[cellIdx].velocity = parentPlate.velocity;
    u_PlateCells[cellIdx].plateId = int(bestPlate1);
    u_PlateCells[cellIdx].baseHeight = parentPlate.baseHeight;
    u_PlateCells[cellIdx].boundaryDist = clamp((minDist2 - minDist1) / 0.4, 0.0, 1.0);
}