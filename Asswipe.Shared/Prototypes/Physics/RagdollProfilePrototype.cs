using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Physics;

/// <summary>
/// Bone colliders and joints for one skeleton (<c>- type: ragdollProfile</c>), authored with the Skeleton Collider Editor.
///
/// <para>Each <see cref="BoneColliderDefinition"/> hangs a shape off a bone. The same data is used three ways:</para>
/// <list type="bullet">
/// <item>Hit detection: <see cref="Asswipe.Shared.Physics.BoneColliderMath"/> ray/sweep tests the shapes analytically against
/// the animated bones, so an animated character needs no physics bodies to be hit.</item>
/// <item>Ragdolls: BepuPhysicsSystem turns the colliders into bodies and the joints into constraints, either for one limb
/// chain (partial reaction) or for the whole skeleton (active or limp ragdoll).</item>
/// <item>Damage: <see cref="BoneColliderDefinition.Zone"/> picks the damage multiplier and which armor plates cover the hit.</item>
/// </list>
///
/// Offsets and sizes are metres in the bone's rotation frame, ignoring the bone's scale (the same convention as pose
/// effector targets), so a profile does not depend on the model's import units.
/// </summary>
public sealed class RagdollProfilePrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Entity prototype the profile was authored on (the editor opens it by default).</summary>
    public ProtoId<EntityPrototype> Skeleton = default;

    /// <summary>Total ragdoll mass in kg, split between bodies by <see cref="BoneColliderDefinition.MassFraction"/>.</summary>
    public float TotalMass = 75f;

    /// <summary>Contact friction for ragdoll bodies.</summary>
    public float Friction = 0.8f;

    /// <summary>
    /// Pose key of the relaxed (neutral body posture) pose the joints' tissue tension pulls toward while ragdolled. Author it
    /// in the Animation Editor; while it doesn't exist the hinges (knees, elbows) relax part-bent and the ball joints toward
    /// their rest.
    /// </summary>
    public string NeutralPose = "Ragdoll_Neutral";

    public List<BoneColliderDefinition> Bodies = new();

    public BoneColliderDefinition? Find(string bone)
    {
        foreach (var body in Bodies)
            if (string.Equals(body.Bone, bone, StringComparison.Ordinal)) return body;
        return null;
    }
}

public enum ColliderShapeKind : byte
{
    /// <summary>Segment of <see cref="BoneColliderDefinition.Length"/> along the bone's +Y, swept by <see cref="BoneColliderDefinition.Radius"/>.</summary>
    Capsule = 0,
    Sphere = 1,
    /// <summary>Full extents in <see cref="BoneColliderDefinition.Size"/>.</summary>
    Box = 2,
    /// <summary>Radius x length along +Y.</summary>
    Cylinder = 3
}

/// <summary>Body region a collider stands for; picks damage multipliers, armor coverage and hit-reaction chains.</summary>
public enum HitZone : byte
{
    Other = 0,
    Head,
    Neck,
    Chest,
    Abdomen,
    Pelvis,
    UpperArm,
    LowerArm,
    Hand,
    UpperLeg,
    LowerLeg,
    Foot,
    Tail,
    Appendage
}

public enum RagdollJointKind : byte
{
    /// <summary>Free ball joint with a swing cone and twist range (shoulders, hips, spine, neck).</summary>
    Ball = 0,
    /// <summary>One rotational axis (<see cref="BoneJointDefinition.HingeAxis"/>) with an angle range (knees, elbows).</summary>
    Hinge = 1,
    /// <summary>Welded to the parent body (no relative motion).</summary>
    Fixed = 2,
    /// <summary>No joint: the body is a free root (the pelvis/hips) or an unattached piece.</summary>
    None = 3
}

public sealed class BoneColliderDefinition
{
    public string Bone = string.Empty;

    public ColliderShapeKind Shape = ColliderShapeKind.Capsule;

    /// <summary>Capsule/sphere/cylinder radius (m).</summary>
    public float Radius = 0.06f;

    /// <summary>Capsule segment / cylinder length along the bone's +Y (m).</summary>
    public float Length = 0.25f;

    /// <summary>Box full extents (m).</summary>
    public Vector3 Size = new(0.2f, 0.2f, 0.2f);

    /// <summary>Shape centre relative to the bone head, bone rotation frame, metres.</summary>
    public Vector3 Offset;

    /// <summary>Shape rotation relative to the bone (quaternion or Euler degrees in YAML).</summary>
    public Quaternion Rotation = Quaternion.Identity;

    /// <summary>Per-axis multiplier on the shape's dimensions (X/Z scale the radius, Y the length; box scales each axis).</summary>
    public Vector3 Scale = Vector3.One;

    /// <summary>Share of <see cref="RagdollProfilePrototype.TotalMass"/> (normalised over all bodies).</summary>
    public float MassFraction = 0.05f;

    public HitZone Zone = HitZone.Other;

    public BoneJointDefinition Joint = new();
}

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
