using System.Numerics;

using Asswipe.Engine;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Planet;

public struct QuadtreeComponent : IComponent
{
    public CubeFace Face { get; }
    public int Level { get; }
    public Vector2 Position { get; } // UV Center offset in range [-1, 1]
    public float Size { get; }       // Extents in face space
    public double PlanetRadius;     // Dynamic radius in meters

    public Vector3D<double> CenterWorldPos { get; }
    public float BoundingRadius { get; }
    public Entity PlanetEntity;
    public QuadtreeComponent(CubeFace face, Vector2 position, float size, int level, double planetRadius, Entity planetEntity)
    {
        Face = face;
        Position = position;
        Size = size;
        Level = level;
        PlanetRadius = planetRadius;

        // Compute 3D Center
        var (normal, up, right) = CubeFaceUtils.GetFaceVectors(face);
        Vector3D<double> cubePoint = CubeFaceUtils.MapFaceToUnitCubeD(face, position);
        Vector3D<double> spherePoint = CubeFaceUtils.CubeToSphereD(cubePoint) * (float) planetRadius;

        CenterWorldPos = spherePoint;
        BoundingRadius = (size * 0.5f) * (float) planetRadius;
        PlanetEntity = planetEntity;
    }
}
