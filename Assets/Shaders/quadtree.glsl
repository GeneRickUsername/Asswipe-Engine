// Instance data buffer passed to GPU
struct QuadtreeNodeData {
    vec2  position;     // Quadtree node local 2D position offset
    float size;         // Quadtree node size
    uint  face;         // Cube face index (0..5)
    float planetRadius; // Radius of the target planet
};

layout(std140, set = 0, binding = 0) readonly buffer NodeBuffer {
    QuadtreeNodeData nodes[];
};

layout(location = 0) in vec3 inUnitPosition; // Static unit grid vertex [-0.5, 0.5]

// Map 2D cube face coordinate to 3D cube point
vec3 CubeToSphere(vec2 planeCoord, uint face) {
    vec3 cubePoint;
    switch(face) {
        case 0: cubePoint = vec3( 1.0, planeCoord.y, -planeCoord.x); break; // +X
        case 1: cubePoint = vec3(-1.0, planeCoord.y,  planeCoord.x); break; // -X
        case 2: cubePoint = vec3( planeCoord.x,  1.0, -planeCoord.y); break; // +Y
        case 3: cubePoint = vec3( planeCoord.x, -1.0,  planeCoord.y); break; // -Y
        case 4: cubePoint = vec3( planeCoord.x, planeCoord.y,  1.0); break; // +Z
        case 5: cubePoint = vec3(-planeCoord.x, planeCoord.y, -1.0); break; // -Z
    }
    // Spherize cube vector: normalized 3D position * planet radius
    return normalize(cubePoint);
}

void main() {
    QuadtreeNodeData node = nodes[gl_InstanceIndex];
    
    // 1. Scale unit quad vertex to node size and add node offset
    vec2 localPlanePos = node.position + (inUnitPosition.xy * node.size);
    
    // 2. Project 2D plane coordinate onto 3D normalized planet sphere
    vec3 sphereNormal = CubeToSphere(localPlanePos, node.face);
    
    // 3. Sample heightmap / Noise function to displace terrain height
    float height = SampleElevation(sphereNormal); 
    
    vec3 finalWorldPos = sphereNormal * (node.planetRadius + height);
    
    gl_Position = ubo.viewProj * vec4(finalWorldPos, 1.0);
}