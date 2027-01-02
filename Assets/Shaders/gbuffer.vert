#version 450

// Vertex Attributes
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUV;      // UV0: full mesh UVs (effects: dirt / damage masks)
layout(location = 3) in vec4 inColor;
layout(location = 4) in uvec4 inBoneIndices;
layout(location = 5) in vec4 inBoneWeights;
layout(location = 6) in vec2 inUV1;     // x = material slot (0 to 1 over them all), y = extra per-triangle data
layout(location = 7) in vec2 inUV2;     // detail / overlay UVs

struct InstanceData {
    mat4 worldMatrix; // from the origin of the scene, near the camera
    uint boneBufferOffset;
    uint materialSlotOffset; // absolute index into the material slot SSBO (set 2, binding 0)
    uint materialSlotCount;  // 0 = no surface materials: draw the old way
    uint damageLayer;        // layer of this body's damage texture (set 2, binding 3); 0 = none
    float glow;
    float clothWindX;        // world horizontal wind X (m/s) for worn soft clothing
    float clothWindZ;        // world horizontal wind Z (m/s)
    float clothTime;         // 0 = rigid/static; >0.5 = cloth (+t+1); <-0.5 = heavy mail (-(t+1))
    uint clothSimOffset;     // 0 = wind-only; >0 = start of 4 mat4s in globalBones[] for 4x4 XPBD proxy cloth grid
    uint pad0;
    uint pad1;
    uint pad2;
};

// Set 1, Binding 0: Dynamic SSBO for Instanced Draw Call
layout(std430, set = 1, binding = 0) readonly buffer InstanceBuffer {
    InstanceData instances[];
};

// Set 1, Binding 1: Global Bone Matrix SSBO
layout(std430, set = 1, binding = 1) readonly buffer GlobalBoneBuffer {
    mat4 globalBones[];
};

// Push Constants
layout(push_constant) uniform PushConstants {
    mat4 viewProjection;
} pc;

// Stage Outputs to Fragment Shader
layout(location = 0) out vec3 outWorldPos;
layout(location = 1) out vec3 outNormal;
layout(location = 2) out vec2 outUV;
layout(location = 3) out vec4 outColor;
layout(location = 4) out vec2 outUV2;
// Flat: a triangle takes these from its provoking (first) vertex, which makes UV1 per-triangle data.
layout(location = 5) flat out vec2 outTriangleData;
layout(location = 6) flat out uint outMaterialSlot; // 1 + absolute index of the triangle's material slot, 0 = none: draw the old way
layout(location = 7) flat out uint outDamageLayer;
layout(location = 8) flat out float outGlow;

// Which slot of the material a triangle has. UV1.x goes from 0 to 1 over all of them, so with two the first has 0 to 0.5 and the second the rest.
uint MaterialSlotOf(float along, uint offset, uint count) {
    if (count == 0u) return 0u;
    along = clamp(along, 0.0, 1.0);
    return offset + min(uint(along * float(count)), count - 1u) + 1u;
}

void main() {
    InstanceData instance = instances[gl_InstanceIndex];

    mat4 modelMatrix;

    // boneBufferOffset is an absolute index into globalBones[]. 0 is a reserved identity slot, so 0 means unskinned
    // (static meshes, or a skinned mesh whose palette was not uploaded this frame and should draw in bind pose).
    float totalWeight = inBoneWeights.x + inBoneWeights.y + inBoneWeights.z + inBoneWeights.w;
    if (instance.boneBufferOffset > 0u && totalWeight > 0.001) {
        uint baseOffset = instance.boneBufferOffset;
        vec4 w = inBoneWeights / totalWeight; // renormalise in case the importer left a small drift

        mat4 skinMatrix =
            globalBones[baseOffset + inBoneIndices.x] * w.x +
            globalBones[baseOffset + inBoneIndices.y] * w.y +
            globalBones[baseOffset + inBoneIndices.z] * w.z +
            globalBones[baseOffset + inBoneIndices.w] * w.w;

        // Skin in mesh space first, then place the mesh in the world (C# row-vector matrices upload as GLSL column-major,
        // so worldMatrix * skinMatrix * v == v * skin * world on the CPU side).
        modelMatrix = instance.worldMatrix * skinMatrix;
    } else {
        modelMatrix = instance.worldMatrix;
    }

    vec4 worldPosition = modelMatrix * vec4(inPosition, 1.0);
    mat3 normalMatrix = transpose(inverse(mat3(modelMatrix)));
    outNormal = normalize(normalMatrix * inNormal);

    // Lightweight non-clipping vertex cloth wind & gravity sag for worn soft clothing (0 ALU on rigid/static meshes):
    // Clamps any inward normal displacement to >= 0 against the outward body normal so flapping hems, sleeves,
    // skirts, and mail mantles move organically in the breeze without EVER clipping into the wearer's body!
    bool hasClothWind = abs(instance.clothTime) > 0.5;
    if (hasClothWind) {
        float mobSigned = inColor.a;
        float mobility = clamp(abs(mobSigned), 0.0, 1.0);
        if (mobility > 0.001) {
            bool heavyMail = instance.clothTime < 0.0;
            float t = abs(instance.clothTime) - 1.0;
            vec3 outwardN = mobSigned < 0.0 ? -outNormal : outNormal;
            vec3 bodyUp = normalize(mat3(instance.worldMatrix)[1]);
            vec3 windVec = vec3(instance.clothWindX, 0.0, instance.clothWindZ);
            // Project wind perpendicular to local planetary/body up so flapping works at any planet latitude!
            windVec -= bodyUp * dot(windVec, bodyUp);
            float windMag = length(windVec);
            vec3 windDir = windMag > 1e-4 ? (windVec / windMag) : normalize(mat3(instance.worldMatrix)[0]);
            vec3 windCross = normalize(cross(bodyUp, windDir));

            float freq = heavyMail ? 2.3 : 5.0;
            float alongWind = dot(worldPosition.xyz, windDir);
            float acrossWind = dot(worldPosition.xyz, windCross);
            float alongUp = dot(worldPosition.xyz, bodyUp);
            float p1 = alongWind * 6.5 - t * freq + alongUp * 3.6;
            float p2 = acrossWind * 11.5 - t * (freq * 1.68) + alongUp * 2.2;
            float gust = 0.68 + 0.32 * sin(t * 1.25 + alongWind * 0.8);
            float wave = (sin(p1) * 0.68 + sin(p2) * 0.32) * gust;

            float amp = clamp(windMag * (heavyMail ? 0.0040 : 0.0095), 0.0, heavyMail ? 0.013 : 0.030) * mobility;
            // Subtle gravity sag only on truly free-hanging hems/skirts (mobility^3 keeps tucked shirt hems cleanly inside jeans!)
            float sag = (heavyMail ? 0.011 : 0.0035) * mobility * mobility * mobility;
            vec3 disp = windDir * (amp * (0.45 + 0.55 * wave))
                      + outwardN * (amp * (0.14 + 0.14 * wave))
                      - bodyUp * (sag - amp * 0.12 * cos(p2));

            // Selective coarse-proxy XPBD cloth dynamics (capes, trench coat tails, free-hanging flaps):
            // Bilinearly interpolates the 4x4 world-space XPBD displacement grid packed into globalBones[clothSimOffset..+3]!
            if (instance.clothSimOffset > 0u) {
                uint sb = instance.clothSimOffset;
                mat4 r1 = globalBones[sb];
                mat4 r2 = globalBones[sb + 1u];
                mat4 r3 = globalBones[sb + 2u];
                mat4 hdr = globalBones[sb + 3u];

                float cX = hdr[0].x;
                float topY = hdr[0].y;
                float botY = hdr[0].z;
                bool cyclic = hdr[0].w > 0.5;
                float halfW = max(hdr[1].x, 0.10);
                float cZ = hdr[1].y;

                float vFrac = clamp((topY - inPosition.y) / max(topY - botY, 0.05), 0.0, 1.0);
                float vf = vFrac * 3.0;
                int vr0 = min(int(floor(vf)), 2);
                float tv = fract(vf);

                int uc0, uc1;
                float tu;
                if (cyclic) {
                    // Wrap-around skirt (trench coat/hauberk): 4 cardinal columns at 0=+Z, 1=+X, 2=-Z, 3=-X
                    float yaw = atan(inPosition.x - cX, inPosition.z - cZ);
                    float uf = fract(yaw / 6.2831853) * 4.0;
                    uc0 = int(floor(uf)) & 3;
                    uc1 = (uc0 + 1) & 3;
                    tu = smoothstep(0.0, 1.0, fract(uf));
                } else {
                    // Flat width span (cape / coat flap): 4 columns across -halfW .. +halfW
                    float uFrac = clamp(((inPosition.x - cX) / halfW) * 0.5 + 0.5, 0.0, 1.0);
                    float uf = uFrac * 3.0;
                    uc0 = min(int(floor(uf)), 2);
                    uc1 = uc0 + 1;
                    tu = smoothstep(0.0, 1.0, fract(uf));
                }

                vec3 row0a = vec3(0.0); vec3 row0b = vec3(0.0);
                vec3 row1a = r1[uc0].xyz; vec3 row1b = r1[uc1].xyz;
                vec3 row2a = r2[uc0].xyz; vec3 row2b = r2[uc1].xyz;
                vec3 row3a = r3[uc0].xyz; vec3 row3b = r3[uc1].xyz;

                vec3 dA = vr0 == 0 ? mix(row0a, row1a, tv) : (vr0 == 1 ? mix(row1a, row2a, tv) : mix(row2a, row3a, tv));
                vec3 dB = vr0 == 0 ? mix(row0b, row1b, tv) : (vr0 == 1 ? mix(row1b, row2b, tv) : mix(row2b, row3b, tv));
                vec3 xpbdDisp = mix(dA, dB, tu);

                // Weight smoothly by vertex mobility so pinned collar/waist vertices stay 100% locked!
                disp = xpbdDisp * smoothstep(0.02, 0.35, mobility) + disp * 0.55;
            }

            // Strict anti-clipping projection: never push cloth inward closer to the body than its lifted clearance!
            float inward = dot(disp, outwardN);
            if (inward < 0.0) disp -= outwardN * inward;

            worldPosition.xyz += disp;
        }
    }

    outWorldPos = worldPosition.xyz;
    outUV = inUV;
    outColor = hasClothWind ? vec4(inColor.rgb, 1.0) : inColor;
    outUV2 = inUV2;
    outGlow = instance.glow;
    // Flag skinned meshes beyond 190 m with negative triangleData.y (when unpainted) for Fox Engine Bayer LOD fade-out!
    bool fadeSkinned = (instance.boneBufferOffset > 0u) && (length(worldPosition.xyz) > 190.0);
    outTriangleData = fadeSkinned && inUV1.y < 8388608.0 ? vec2(inUV1.x, -1.0) : inUV1;
    outMaterialSlot = MaterialSlotOf(inUV1.x, instance.materialSlotOffset, instance.materialSlotCount);
    outDamageLayer = instance.damageLayer;

    gl_Position = pc.viewProjection * worldPosition;
}