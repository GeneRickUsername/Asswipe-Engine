using System.Numerics;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Graphics.Buffers;
using Silk.NET.Maths;

namespace Asswipe.Engine.Extensions;

public static class TerrainMeshGenerator
{
    /// <summary>
    /// Generates mesh data centered around the node's local surface origin.
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices, Vector3D<double> ChunkCenter) GenerateChunkMeshData(
        QuadtreeComponent node,
        int res)
    {
        Vertex[] vertices = new Vertex[res * res];
        uint[] indices = new uint[(res - 1) * (res - 1) * 6];

        var (normalD, upD, rightD) = CubeFaceUtils.GetFaceVectorsD(node.Face);

        double halfSize = node.Size * 0.5;
        double step = node.Size / (res - 1);
        double planetRadius = node.PlanetRadius;

        // 1. Calculate the exact 3D surface center of THIS chunk
        Vector3D<double> chunkCenterWorldD = GetChunkCenter(node);

        int vIndex = 0;
        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                double localX = (node.Position.X - halfSize) + (x * step);
                double localY = (node.Position.Y - halfSize) + (y * step);

                // 2. Compute 3D position on spherical surface
                Vector3D<double> cubePoint = normalD + (rightD * localX) + (upD * localY);
                Vector3D<double> spherePoint = CubeFaceUtils.CubeToSphereD(cubePoint);
                Vector3D<double> finalPosD = spherePoint * planetRadius;

                // 3. Offset vertex position relative to this chunk's entity origin
                Vector3D<double> localPosD = finalPosD - chunkCenterWorldD;

                Vector3 norm = Vector3.Normalize(spherePoint.ToFloat());
                Vector2 uv = new Vector2((float)x / (res - 1), (float)y / (res - 1));

                vertices[vIndex++] = new Vertex
                {
                    Position = localPosD.ToFloat(),
                    Normal = norm,
                    UV = uv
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

    /// <summary>
    /// Computes the exact double-precision world surface position for a Quadtree node center.
    /// </summary>
    public static Vector3D<double> GetChunkCenter(QuadtreeComponent node)
    {
        var (normalD, upD, rightD) = CubeFaceUtils.GetFaceVectorsD(node.Face);
        Vector3D<double> cubePoint = normalD + (rightD * node.Position.X) + (upD * node.Position.Y);
        Vector3D<double> spherePoint = CubeFaceUtils.CubeToSphereD(cubePoint);
        return spherePoint * node.PlanetRadius;
    }
}