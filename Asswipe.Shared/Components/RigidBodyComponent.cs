using System.Numerics;
using BepuPhysics;

namespace Asswipe.Shared.Components;

public struct RigidBodyComponent : IComponent
{
    public BodyHandle Handle;
    public bool IsCreated;

    public RigidBodyShapeKind ShapeKind;
    public RigidBodyMotionKind MotionKind;

    // For Box: X = width, Y = height, Z = depth
    // For Sphere: X = radius (Y/Z unused)
    // For Cylinder: X = radius, Y = length (Z unused)
    // For Capsule: X = radius, Y = segment length between the cap centres (Z unused)
    public Vector3 Dimensions;
    public float Mass;
    public float SpeculativeMargin;
}
