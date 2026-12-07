using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.IK;

public struct ProceduralLocomotionComponent : IComponent
{
    public float CycleSpeed;       // Cycles per second (0 when idle)
    public float CurrentPhase;     // [0..1)
    public Vector3 MoveDirection;  // Normalized horizontal movement direction
    public float MoveSpeed;        // Current ground speed
    public List<ProceduralGaitLimbData> Limbs;
}

