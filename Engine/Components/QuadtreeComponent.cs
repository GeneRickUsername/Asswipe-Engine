using System.Numerics;
using Asswipe.Engine.Extensions;

namespace Asswipe.Engine.Components;

public struct QuadtreeComponent : IComponent
{
    public CubeFace Face { get; }
    public int Level { get; }
    public Vector2 Position { get; } // UV Center offset in range [-1, 1]
    public float Size { get; }       // Extents in face space

    public QuadtreeComponent[]? Children { get; private set; }
    public bool IsLeaf => Children == null;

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
        Vector3 cubePoint = normal + (right * position.X) + (up * position.Y);
        Vector3 spherePoint = CubeFaceUtils.CubeToSphere(cubePoint);

        CenterWorldPos = spherePoint * planetRadius;
        BoundingRadius = MathF.Sqrt(2.0f) * size * planetRadius; // Approximate chunk sphere bounds
    }

    public void Split(float planetRadius)
    {
        float halfSize = Size * 0.5f;
        float quarterSize = Size * 0.25f;

        Children = new QuadtreeComponent[4]
        {
            new(Face, Position + new Vector2(-quarterSize,  quarterSize), halfSize, Level + 1, planetRadius), // Top-Left
            new(Face, Position + new Vector2( quarterSize,  quarterSize), halfSize, Level + 1, planetRadius), // Top-Right
            new(Face, Position + new Vector2(-quarterSize, -quarterSize), halfSize, Level + 1, planetRadius), // Bottom-Left
            new(Face, Position + new Vector2( quarterSize, -quarterSize), halfSize, Level + 1, planetRadius)  // Bottom-Right
        };
    }

    public void Merge()
    {
        Children = null;
    }
}