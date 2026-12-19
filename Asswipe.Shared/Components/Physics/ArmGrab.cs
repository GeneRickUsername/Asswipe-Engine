using System.Numerics;
using BepuPhysics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>One arm's grab.</summary>
public struct ArmGrab
{
    public ArmTask Task;
    public bool IsGrabbing;
    /// <summary>The hand's hold: a <c>BallSocket</c> to a body, or a one-body linear servo to a static's point.</summary>
    public BepuPhysics.ConstraintHandle GrabConstraint;
    public bool HasConstraint;
    public Vector3 TargetWorldPoint;
    /// <summary>Strongest pull (N) the hand holds before it lets go.</summary>
    public float MaxGripForce;
    /// <summary>Share of the arm chain the balance owns (0..1), blended over the base pose.</summary>
    public float Weight;
    /// <summary>Seconds the body has been steady while holding.</summary>
    public float SteadyTime;
    /// <summary>What it reaches for: a static (the world) or a body.</summary>
    public bool TargetIsStatic;
    public BodyHandle TargetBody;
    /// <summary>The grab point in <see cref="TargetBody"/>'s frame (it moves with the body).</summary>
    public Vector3 TargetLocal;
}

