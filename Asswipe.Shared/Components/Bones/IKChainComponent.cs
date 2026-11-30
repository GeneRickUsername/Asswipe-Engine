using System.Numerics;
using Arch.Core;

namespace Asswipe.Shared.Components.Bones;

public struct IKChainComponent : IComponent
{
    public Entity TargetEntity;     // Entity the chain tries to touch
    public Vector3 TargetPosition;  // Fallback world target if TargetEntity is null
    public int ChainLength;         // Number of bones back to root (e.g., 3 for Shoulder -> Elbow -> Wrist)
    public int Iterations;          // Max FABRIK passes per frame (e.g., 10)
    public float Tolerance;         // Distance threshold to stop early (e.g., 0.001f)
}


