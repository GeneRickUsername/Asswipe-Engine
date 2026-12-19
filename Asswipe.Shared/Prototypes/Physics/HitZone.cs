using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Physics;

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

