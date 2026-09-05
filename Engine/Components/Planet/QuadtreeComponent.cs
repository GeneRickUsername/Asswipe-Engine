using System.Numerics;
using Asswipe.Engine.Extensions;

namespace Asswipe.Engine.Components.Planet;

public struct QuadtreeComponent : IComponent
{
    public CubeFace Face { get; }
    public int Level { get; }
    public Vector2 Position { get; } // UV Center offset in range [-1, 1]
    public float Size { get; }       // Extents in face space

    public Vector3 CenterWorldPos { get; }
    public float BoundingRadius { get; }

    public QuadtreeComponent(CubeFace face, Vector2 position, float size, int level, float planetRadius)
    {
        Face = face;
        Position = position;
        Size = size;
        Level = level;

        // Compute 3D Center
        var (normal, up, right) = CubeFaceUtils.GetFaceVectors(face);
        Vector3 cubePoint = normal + right * position.X + up * position.Y;
        Vector3 spherePoint = CubeFaceUtils.CubeToSphere(cubePoint);

        CenterWorldPos = spherePoint * planetRadius;
        BoundingRadius = MathF.Sqrt(2.0f) * size * planetRadius;
    }
}