using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Animation;

/// <summary>Where a strike pose lands (see <see cref="PosePrototype.Strike"/> and <c>Asswipe.Shared.Combat.StrikeZones</c>).</summary>
public sealed class PoseStrike
{
    /// <summary>High (the head), middle (the trunk) or low (the groin and legs).</summary>
    public Asswipe.Shared.Prototypes.Combat.AttackHeight Band = Asswipe.Shared.Prototypes.Combat.AttackHeight.Mid;
    /// <summary>Distance (m, centre to centre) to the opponent the blow is made for: a press prefers the strikes made for
    /// the distance it is at. 0: any distance.</summary>
    public float Distance;
    /// <summary>The limbs inside the band's sphere: each lands the blow (a fist, both hands in a clap, the head in a
    /// headbutt).</summary>
    public List<PoseStrikeEffector> Effectors = new();
}

