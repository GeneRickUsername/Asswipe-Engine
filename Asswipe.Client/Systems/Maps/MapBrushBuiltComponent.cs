using System.Numerics;
using Asswipe.Shared.Components.Maps;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Maps;

/// <summary>Client-side build state of a <see cref="MapBrushComponent"/> (what was last turned into a mesh and a static).</summary>
public struct MapBrushBuiltComponent : IComponent
{
    public StaticHandle Static;
    public bool HasStatic;
    public Vector3 Size;
    public Vector3D<double> Position;
    public Quaternion Rotation;
    public Vector4 Color;
    public bool Collide;
    public bool Visible;
}

