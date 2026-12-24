using Asswipe.Shared.Prototypes.Combat;
namespace Asswipe.Shared.Prototypes.Animation;

/// <summary>Where a strike pose lands (see <see cref="PosePrototype.Strike"/> and <c>Asswipe.Shared.Combat.StrikeZones</c>).</summary>
public sealed class PoseStrike
{
    /// <summary>High (the head), middle (the trunk) or low (the groin and legs).</summary>
    public AttackHeight Band = Asswipe.Shared.Prototypes.Combat.AttackHeight.Mid;
    /// <summary>Distance (m, centre to centre) to the opponent the blow is made for: a press prefers the strikes made for
    /// the distance it is at. 0: any distance.</summary>
    public float Distance;

    /// <summary>Animation editor capture sphere in rig space. Zero radius identifies a legacy pose.</summary>
    public System.Numerics.Vector3 Center;
    public float Radius;
    /// <summary>Target height above the supporting foot plane in metres. Older poses only specify Band.</summary>
    public float? EffectiveHeight;

    /// <summary>Empty keeps automatic multi-limb aiming. All contacts still participate in sweeps.</summary>
    public string TargetBone = string.Empty;

    public string ActiveTarget() =>
        !string.IsNullOrEmpty(TargetBone) && Effectors.Exists(e => e.Bone == TargetBone) ? TargetBone : string.Empty;

    public bool Aims(string bone) => ActiveTarget() is not { Length: > 0 } target || target == bone;
    /// <summary>The limbs inside the band's sphere: each lands the blow (a fist, both hands in a clap, the head in a
    /// headbutt).</summary>
    public List<PoseStrikeEffector> Effectors = new();
}

