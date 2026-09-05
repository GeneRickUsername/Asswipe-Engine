using System.Numerics;
using Asswipe.Engine.Components.Planet;

namespace Asswipe.Engine.Extensions;

public static class TerrainMeshGenerator
{
    public static (Vector3[] Vertices, uint[] Indices) GenerateChunkMeshData(QuadtreeComponent node, int res, float planetRadius = 6371000f)
    {
        Vector3[] vertices = new Vector3[res * res];
        uint[] indices = new uint[(res - 1) * (res - 1) * 6];

        var (normal, up, right) = CubeFaceUtils.GetFaceVectors(node.Face);
        float step = node.Size / (res - 1);
        Vector2 startUV = node.Position - new Vector2(node.Size * 0.5f);

        int vIndex = 0;
        for (int y = 0; y < res; y++)
        {
            for (int x = 0; x < res; x++)
            {
                Vector2 uv = startUV + new Vector2(x * step, y * step);
                Vector3 cubePoint = normal + (right * uv.X) + (up * uv.Y);
                Vector3 spherePoint = CubeFaceUtils.CubeToSphere(cubePoint);

                vertices[vIndex++] = spherePoint * planetRadius;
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
                indices[iIndex++] = row2;
                indices[iIndex++] = row1 + 1;

                indices[iIndex++] = row1 + 1;
                indices[iIndex++] = row2;
                indices[iIndex++] = row2 + 1;
            }
        }

        return (vertices, indices);
    }
}