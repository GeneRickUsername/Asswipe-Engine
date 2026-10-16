using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Bones;

public struct IKEffectorComponent : IComponent
{
    public Entity TargetEntity;       // Target position/rotation effector follows
    public Entity EndEffectorBone;    // Tip of the IK chain
    public int ChainLength;           // Number of parent bones back to solve
}
