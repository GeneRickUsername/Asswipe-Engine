using System.Numerics;
using Asswipe.Shared.Components.IK;

namespace Asswipe.Shared.Extensions;

/// <summary>A joint limit expressed in the solver's (world-aligned, chain-root-relative) frame.</summary>
public struct FabrikJointLimit
{
    public IKConstraintType Type;

    /// <summary>Cone: max deflection from the parent segment's direction, in radians.</summary>
    public float MaxConeRadians;

    /// <summary>Hinge: rotation axis in solver space (unit length).</summary>
    public Vector3 HingeAxis;
    public float MinHingeRadians;
    public float MaxHingeRadians;

    public static FabrikJointLimit From(in IKJointConstraintComponent c, Quaternion jointWorldRotation)
    {
        var limit = new FabrikJointLimit { Type = c.Type };
        const float degToRad = MathF.PI / 180f;

        switch (c.Type)
        {
            case IKConstraintType.Cone:
                limit.MaxConeRadians = MathF.Max(0f, c.MaxAngleDegrees) * degToRad;
                break;

            case IKConstraintType.Hinge:
                Vector3 axis = c.HingeAxis.LengthSquared() > 1e-10f ? Vector3.Normalize(c.HingeAxis) : Vector3.UnitX;
                axis = Vector3.Transform(axis, jointWorldRotation);
                limit.HingeAxis = axis.LengthSquared() > 1e-10f ? Vector3.Normalize(axis) : Vector3.UnitX;

                float maxDeg = c.MaxHingeAngleDegrees != 0f ? c.MaxHingeAngleDegrees : c.MaxAngleDegrees;
                float minDeg = c.MinAngleDegrees;
                if (minDeg > maxDeg) (minDeg, maxDeg) = (maxDeg, minDeg);
                limit.MinHingeRadians = minDeg * degToRad;
                limit.MaxHingeRadians = maxDeg * degToRad;
                break;
        }

        return limit;
    }
}

