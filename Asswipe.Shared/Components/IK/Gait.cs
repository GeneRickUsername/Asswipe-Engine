using System.Numerics;

namespace Asswipe.Shared.Components.IK;

public enum GaitLimbRole : byte
{
    LeftFoot,
    RightFoot,
    LeftHand,
    RightHand
}

public struct ProceduralGaitLimbData
{
    public GaitLimbRole Role;
    public string EndEffectorBone;
    public float PhaseOffset;      // 0 = in-phase, 0.5 = alternating (e.g., left/right stride)
    public float StrideLength;     // Forward/back excursion in meters
    public float StrideHeight;     // Lift height during swing arc in meters
    public float LateralOffset;    // Left/right hip or shoulder offset
    public Vector3 RestLocalOffset;
}

public struct ProceduralLocomotionComponent : IComponent
{
    public float CycleSpeed;       // Cycles per second (0 when idle)
    public float CurrentPhase;     // [0..1)
    public Vector3 MoveDirection;  // Normalized horizontal movement direction
    public float MoveSpeed;        // Current ground speed
    public List<ProceduralGaitLimbData> Limbs;
}