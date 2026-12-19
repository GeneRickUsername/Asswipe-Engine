using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// One vital spot a strike can aim at (<c>- type: vitalSpot</c>): where it is on a body, so strike targeting solves a limb
/// toward it. The bone names and offsets that used to be a table inside the combat system live here.
/// <code>
/// - type: vitalSpot
///   id: Temple
///   bone: head
///   local: [0.07, 0.09, 0.02]    # character-space offset from the bone head (+X is the body's left)
///   mirrorX: true                # the X offset flips with the side the blow comes round to
///   defaultHeight: High          # the spot a High arm blow aims at when the move names none
///   defaultLeg: true             # ... a leg blow
/// </code>
/// A <c>{side}</c> in a bone name becomes <c>.L</c> or <c>.R</c>, by the side of the target the limb comes round to (the
/// attacker's right meets the target's left).
/// </summary>
public sealed class VitalSpotPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>The bone the spot is measured from (<c>{side}</c> = the side tag).</summary>
    public string Bone = string.Empty;

    /// <summary>Offset from the bone head, in the target's frame (m).</summary>
    public Vector3 Local;

    /// <summary>The offset's X is multiplied by the side (+1 = the target's left).</summary>
    public bool MirrorX;

    /// <summary>When set, the spot is measured from halfway between <see cref="Bone"/> and this bone (the middle of a thigh).</summary>
    public string? MidpointBone;

    /// <summary>The spot an unnamed blow of this height aims at (with <see cref="DefaultLeg"/>); null = never a default.</summary>
    public AttackHeight? DefaultHeight;

    /// <summary>Whether the default is for blows from a leg (else an arm).</summary>
    public bool DefaultLeg;
}
