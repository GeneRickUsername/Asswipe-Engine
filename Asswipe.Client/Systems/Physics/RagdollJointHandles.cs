using System.Numerics;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;
using BepuUtilities;

namespace Asswipe.Systems.Physics;

/// <summary>Constraint handles of one ragdoll joint (any of them may be absent, depending on the joint kind).</summary>
public sealed class RagdollJointHandles
{
    public ConstraintHandle? Socket;
    public ConstraintHandle? Swing;
    public ConstraintHandle? Twist;
    public ConstraintHandle? Hinge;
    public ConstraintHandle? Weld;
    public ConstraintHandle? Servo;
    /// <summary>Passive tissue tension: a weak second servo toward the relaxed (neutral) pose, always on.</summary>
    public ConstraintHandle? Tension;
    /// <summary>Soft limits: a viscous brake on the joint's relative spin, on in the soft zone before a stop.</summary>
    public ConstraintHandle? Brake;

    /// <summary>The joint's limits as built, for the soft limits (radians; measured from <see cref="RestRelative"/>).</summary>
    public RagdollJointKind Kind;
    /// <summary>Child body orientation in the parent body's frame at rest (the zero of every limit).</summary>
    public Quaternion RestRelative = Quaternion.Identity;
    /// <summary>Hinge axis in the child body's frame (Hinge joints).</summary>
    public Vector3 HingeAxisLocal = Vector3.UnitX;
    public float SwingMax, TwistMin, TwistMax, HingeMin, HingeMax;

    public IEnumerable<ConstraintHandle> All()
    {
        if (Socket is { } a) yield return a;
        if (Swing is { } b) yield return b;
        if (Twist is { } c) yield return c;
        if (Hinge is { } d) yield return d;
        if (Weld is { } e) yield return e;
        if (Servo is { } f) yield return f;
        if (Tension is { } g) yield return g;
        if (Brake is { } h) yield return h;
    }
}

