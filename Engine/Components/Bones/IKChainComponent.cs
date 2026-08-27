using System.Numerics;

namespace Asswipe.Engine.Components.Bones;

public struct IKChainComponent : IComponent
{
    public Entity[] Joints;          // Ordered from Chain Root -> End Effector
    public float[] LinkLengths;       // Distance between adjacent joints in bind pose
    public Vector3 TargetPosition;    // Target world space coordinate
    public int Iterations;            // Solves per frame (e.g., 5-10)
    public float Tolerance;           // Epsilon for early exit
}