using System.Numerics;
using BepuPhysics;

namespace Asswipe.Shared.Components;

public enum RigidBodyShapeKind : byte
{
    Box = 0,
    Sphere = 1,
    Cylinder = 2
}

public enum RigidBodyMotionKind : byte
{
    Dynamic = 0,
    Kinematic = 1
}

public struct RigidBodyComponent : IComponent
{
    public BodyHandle Handle;
    public bool IsCreated;

    public RigidBodyShapeKind ShapeKind;
    public RigidBodyMotionKind MotionKind;

    // For Box: X = width, Y = height, Z = depth
    // For Sphere: X = radius (Y/Z unused)
    // For Cylinder: X = radius, Y = length (Z unused)
    public Vector3 Dimensions;
    public float Mass;
    public float SpeculativeMargin;
}