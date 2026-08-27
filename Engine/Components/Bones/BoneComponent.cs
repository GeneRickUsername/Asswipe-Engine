using System.Numerics;

namespace Asswipe.Engine.Components.Bones;

public struct BoneComponent : IComponent
{
    public int BoneIndex;             // Index into SkeletonComponent.BoneEntities
    public Entity SkeletonRoot;       // Reference to owner skeleton entity
    public Vector3 MinAngularConstraint; // e.g., Euler angle constraints for FABRIK
    public Vector3 MaxAngularConstraint;
}