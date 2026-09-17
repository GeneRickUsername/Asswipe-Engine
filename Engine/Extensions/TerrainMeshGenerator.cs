using System.Numerics;
using Asswipe.Engine.Components.Planet;
using Asswipe.Engine.Graphics.Buffers;

namespace Asswipe.Engine.Extensions;

public static class TerrainMeshGenerator
{
    public static (Vertex[] Vertices, uint[] Indices) GenerateChunkMeshData(QuadtreeComponent node, int res)
    {
        Vertex[] vertices = new Vertex[res * res];
        uint[] indices = new uint[(res - 1) * (res - 1) * 6];

        var (normal, up, right) = CubeFaceUtils.GetFaceVectors(node.Face);

        float halfSize = node.Size * 0.5f;
        float step = node.Size / (res - 1);

        int vIndex = 0;
        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                float localX = (node.Position.X - halfSize) + (x * step);
                float localY = (node.Position.Y - halfSize) + (y * step);

                Vector3 cubePoint = normal + (right * localX) + (up * localY);
                Vector3 spherePoint = CubeFaceUtils.CubeToSphere(cubePoint);
                Vector3 finalPos = spherePoint * node.PlanetRadius;

                // Calculate exact smooth sphere normal
                Vector3 norm = Vector3.Normalize(finalPos);

                // Compute UV coordinates [0.0 to 1.0] across the quad chunk
                Vector2 uv = new Vector2((float)x / (res - 1), (float)y / (res - 1));

                // Pack into the full engine Vertex layout
                vertices[vIndex++] = new Vertex
                {
                    Position = finalPos,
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

        return (vertices, indices);
    }
}