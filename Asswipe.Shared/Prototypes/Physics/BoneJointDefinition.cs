using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Physics;

public sealed class BoneJointDefinition
{
    public RagdollJointKind Kind = RagdollJointKind.Ball;

    /// <summary>Ball joint: maximum angle between the bone and its rest direction relative to the parent body.</summary>
    public float SwingLimitDegrees = 45f;

    /// <summary>Twist range about the bone axis (ball joints).</summary>
    public float TwistMinDegrees = -30f;
    public float TwistMaxDegrees = 30f;

    /// <summary>Hinge axis in the bone's frame.</summary>
    public Vector3 HingeAxis = Vector3.UnitX;

    /// <summary>Hinge range, measured from the rest pose.</summary>
    public float HingeMinDegrees = -5f;
    public float HingeMaxDegrees = 140f;

    /// <summary>Muscle strength multiplier for active ragdoll pose matching (1 = profile default).</summary>
    public float Strength = 1f;
}

