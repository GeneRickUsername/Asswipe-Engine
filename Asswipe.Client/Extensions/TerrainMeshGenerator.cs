using System.Numerics;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Extensions;

public static class TerrainMeshGenerator
{
    /// <summary>
    /// Generates a static, flat base grid mesh (ranging from [0, 1] in local X/Y) 
    /// to be shared across all instanced terrain chunks and displaced entirely on the GPU.
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) GenerateBaseGrid(int res)
    {
        Vertex[] vertices = new Vertex[res * res];
        uint[] indices = new uint[(res - 1) * (res - 1) * 6];

        int vIndex = 0;
        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                float u = (float)x / (res - 1);
                float v = (float)y / (res - 1);

                vertices[vIndex++] = new Vertex
                {
                    Position = new Vector3(u, v, 0.0f),
                    Normal = new Vector3(0.0f, 0.0f, 1.0f),
                    UV = new Vector2(u, v)
                };
            }
        }

        int iIndex = 0;
        for (int y = 0; y < res - 1; y++)
        {
            for (int x = 0; x < res - 1; x++)
            {
                uint row1 = (uint)(y * res + x);
                uint row2 = (uint)((y + 1) * res + x);

                indices[iIndex++] = row1;
                indices[iIndex++] = row1 + 1;
                indices[iIndex++] = row2;

                indices[iIndex++] = row1 + 1;
                indices[iIndex++] = row2 + 1;
                indices[iIndex++] = row2;
            }
        }

        return (vertices, indices);
    }

    public static (Vertex[] Vertices, uint[] Indices, Vector3D<double> ChunkCenter) GenerateChunkMeshData(
        QuadtreeComponent node,
        int res,
        float[] heightmapData,
        uint heightmapWidth,
        uint heightmapHeight,
        double maxDisplacementHeight)
    {
        Vertex[] vertices = new Vertex[res * res];
        uint[] indices = new uint[(res - 1) * (res - 1) * 6];

        var (normalD, upD, rightD) = CubeFaceUtils.GetFaceVectorsD(node.Face);

        double halfSize = node.Size * 0.5;
        double step = node.Size / (res - 1);
        double planetRadius = node.PlanetRadius;

        Vector3D<double> chunkCenterWorldD = GetChunkCenter(node);

        int vIndex = 0;
        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                double localX = (node.Position.X - halfSize) + (x * step);
                double localY = (node.Position.Y - halfSize) + (y * step);

                // 1. Compute unit sphere direction
                Vector3D<double> cubePoint = normalD + (rightD * localX) + (upD * localY);
                Vector3D<double> spherePointD = CubeFaceUtils.CubeToSphereD(cubePoint);
                Vector3 sphereDirFloat = spherePointD.ToFloat();

                // 2. Convert spherical point to Equirectangular UV
                Vector2 globalUv = HeightmapSampler.SphereToEquirectangularUV(sphereDirFloat);

                // 3. Sample height value [0.0..1.0] from compute shader output
                float rawHeightSample = HeightmapSampler.SampleBilinearRChannel(
                    heightmapData,
                    heightmapWidth,
                    heightmapHeight,
                    globalUv
                );

                // 4. Calculate displaced 3D position
                double totalRadius = planetRadius + (rawHeightSample * maxDisplacementHeight);
                Vector3D<double> finalPosD = spherePointD * totalRadius;

                // 5. Offset position relative to chunk's double-precision origin
                Vector3D<double> localPosD = finalPosD - chunkCenterWorldD;

                Vector3 norm = Vector3.Normalize(sphereDirFloat);
                Vector2 localUv = new Vector2((float)x / (res - 1), (float)y / (res - 1));

                vertices[vIndex++] = new Vertex
                {
                    Position = localPosD.ToFloat(),
                    Normal = norm,
                    UV = localUv
                };
            }
        }

        int iIndex = 0;
        for (int y = 0; y < res - 1; y++)
        {
            for (int x = 0; x < res - 1; x++)
            {
                uint row1 = (uint)(y * res + x);
                uint row2 = (uint)((y + 1) * res + x);

                indices[iIndex++] = row1;
                indices[iIndex++] = row1 + 1;
                indices[iIndex++] = row2;

                indices[iIndex++] = row1 + 1;
                indices[iIndex++] = row2 + 1;
                indices[iIndex++] = row2;
            }
        }

        return (vertices, indices, chunkCenterWorldD);
    }

    public static Vector3D<double> GetChunkCenter(QuadtreeComponent node)
    {
        var (normalD, upD, rightD) = CubeFaceUtils.GetFaceVectorsD(node.Face);
        Vector3D<double> cubePoint = normalD + (rightD * node.Position.X) + (upD * node.Position.Y);
        Vector3D<double> spherePoint = CubeFaceUtils.CubeToSphereD(cubePoint);
        return spherePoint * node.PlanetRadius;
    }
}
