using Asswipe.Shared.Prototypes.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Physics;

/// <summary>A physics body made from a <see cref="BoneColliderDefinition"/>.</summary>
public struct ColliderBody
{
    public BodyHandle Handle;
    public TypedIndex Shape;
    public BodyInertia Inertia;
    public float Mass;
    public bool Kinematic;
}

