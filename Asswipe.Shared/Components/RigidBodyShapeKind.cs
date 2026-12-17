using System.Numerics;
using BepuPhysics;

namespace Asswipe.Shared.Components;

public enum RigidBodyShapeKind : byte
{
    Box = 0,
    Sphere = 1,
    Cylinder = 2,
    /// <summary>X = radius, Y = segment length (between the cap centres).</summary>
    Capsule = 3,
    /// <summary>Several shapes from the entity's <see cref="ColliderSetComponent"/> in one Bepu compound.</summary>
    Compound = 4
}

