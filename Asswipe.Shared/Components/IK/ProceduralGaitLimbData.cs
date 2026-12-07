using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.IK;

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

