using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Physics;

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

