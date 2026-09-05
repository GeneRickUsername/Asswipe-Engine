using System.Numerics;
using Asswipe.Engine.Extensions;

namespace Asswipe.Engine.Components.Planet;

public struct QuadtreeComponent : IComponent
{
    public CubeFace Face { get; }
    public int Level { get; }
    public Vector2 Position { get; } // UV Center offset in range [-1, 1]
    public float Size { get; }       // Extents in face space
    public float PlanetRadius;     // Dynamic radius in meters

    public Vector3 CenterWorldPos { get; }
    public float BoundingRadius { get; }

    public QuadtreeComponent(CubeFace face, Vector2 position, float size, int level, float planetRadius)
    {
        Face = face;
        Position = position;
        Size = size;
        Level = level;
        PlanetRadius = planetRadius;

        // Compute 3D Center
        var (normal, up, right) = CubeFaceUtils.GetFaceVectors(face);
        Vector3 cubePoint = CubeFaceUtils.MapFaceToUnitCube(face, position);
        Vector3 spherePoint = CubeFaceUtils.CubeToSphere(cubePoint) * planetRadius;

        CenterWorldPos = spherePoint;
        BoundingRadius = (size * 0.5f) * planetRadius;
    }
}