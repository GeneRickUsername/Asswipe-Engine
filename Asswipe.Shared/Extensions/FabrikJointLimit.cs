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

    /// <summary>
    /// Hinge: let the bend plane turn with the limb. Only the bend amount and its side (relative to
    /// <see cref="HingeAxis"/>) are limited. Use for joints under a ball joint whose plane is set by that ball joint
    /// (elbows under a free shoulder); a strict, world-fixed plane would make off-plane targets unreachable.
    /// </summary>
    public bool AllowTwist;

    // ---- Anatomical joints (Pivot, Saddle, Condyloid, Plane, BallAndSocket): see IKConstraintType ----

    /// <summary>Swing ranges in radians, all zero or positive: how far the bone may turn about its rest-frame +X (XPos,
    /// +Y toward +Z), -X (XNeg), +Z (ZPos, +Y toward -X) and -Z (ZNeg).</summary>
    public float SwingXPos, SwingXNeg, SwingZPos, SwingZNeg;
    /// <summary>Twist range about the bone's own +Y, radians (min &lt;= 0 &lt;= max).</summary>
    public float TwistMin, TwistMax;
    /// <summary>Saddle: the two swings are clamped independently (a rectangle) instead of on an ellipse.</summary>
    public bool Rectangular;

    /// <summary>The bone's rest rotation relative to its parent bone (identity-length when known; zero = unknown).</summary>
    public Quaternion RestLocal;
    /// <summary>The parent bone's world (solver-space) rotation when the solve started.</summary>
    public Quaternion ParentStart;
    /// <summary>The parent segment's direction when the solve started; zero when the parent does not move in this solve
    /// (the chain's source joint), so <see cref="ParentStart"/> is final.</summary>
    public Vector3 ParentStartDir;

    public readonly bool UsesRestFrame => IsAnatomical(Type);

    public static bool IsAnatomical(IKConstraintType t) =>
        t is IKConstraintType.Pivot or IKConstraintType.Saddle or IKConstraintType.Condyloid or IKConstraintType.Plane or IKConstraintType.BallAndSocket;

    /// <summary>Largest swing in any direction (radians).</summary>
    public readonly float MaxSwing => MathF.Max(MathF.Max(SwingXPos, SwingXNeg), MathF.Max(SwingZPos, SwingZNeg));

    /// <summary>
    /// The joint's rest frame in solver space for a parent segment now pointing along <paramref name="parentDir"/>: the
    /// parent's start rotation turned by the same shortest arc its segment turned (what the write-back gives it), then the
    /// bone's rest rotation under it.
    /// </summary>
    public readonly Quaternion FrameFor(Vector3 parentDir)
    {
        if (RestLocal.LengthSquared() < 0.5f || ParentStart.LengthSquared() < 0.5f)
        {
            // No rest data: neutral along the parent segment.
            return FabrikSolver.TryNormalize(parentDir, out var p) ? FabrikSolver.FromToRotation(Vector3.UnitY, p) : Quaternion.Identity;
        }
        Quaternion parent = ParentStart;
        if (ParentStartDir.LengthSquared() > FabrikSolver.EpsilonSq && parentDir.LengthSquared() > FabrikSolver.EpsilonSq)
            parent = Quaternion.Normalize(Quaternion.Concatenate(parent, FabrikSolver.FromToRotation(ParentStartDir, parentDir)));
        return Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(RestLocal), parent));
    }

    /// <summary>Fills the rest-frame data of an anatomical limit (others are left alone).</summary>
    public void SetFrame(Quaternion restLocal, Quaternion parentStart, Vector3 parentStartDir)
    {
        if (!UsesRestFrame) return;
        RestLocal = restLocal;
        ParentStart = parentStart;
        ParentStartDir = parentStartDir;
    }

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
                limit.AllowTwist = c.AllowTwist;
                break;

            default:
                if (!IsAnatomical(c.Type)) break;
                // Limits measured from rest: a max of 0 locks that side; ranges are capped where the math stays sane
                // (an ellipse reaches at most straight back, a rectangle keeps each swing under 90 deg).
                float cap = c.Type == IKConstraintType.Saddle ? 89f : 180f;
                limit.SwingXPos = Math.Clamp(c.SwingXMaxDegrees, 0f, cap) * degToRad;
                limit.SwingXNeg = Math.Clamp(-c.SwingXMinDegrees, 0f, cap) * degToRad;
                limit.SwingZPos = Math.Clamp(c.SwingZMaxDegrees, 0f, cap) * degToRad;
                limit.SwingZNeg = Math.Clamp(-c.SwingZMinDegrees, 0f, cap) * degToRad;
                limit.TwistMin = Math.Clamp(c.TwistMinDegrees, -180f, 0f) * degToRad;
                limit.TwistMax = Math.Clamp(c.TwistMaxDegrees, 0f, 180f) * degToRad;
                limit.Rectangular = c.Type == IKConstraintType.Saddle;
                break;
        }

        return limit;
    }
}

