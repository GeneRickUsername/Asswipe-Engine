using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Physics;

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

