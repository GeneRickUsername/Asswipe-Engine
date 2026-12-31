using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>What a bone of a body part is in a fight. Its hit shape follows the skin.</summary>
public sealed class PartBone
{
    public string Bone { get; set; } = string.Empty;
    /// <summary>What a hit has to get through here. None: it has no layers.</summary>
    public ProtoId<BodyPartPrototype> Layers { get; set; }
    /// <summary>Null: what a bone with this name usually is.</summary>
    public HitZone? Zone { get; set; }
    /// <summary>How far it bends in a ragdoll. Null: as a bone with this name usually does.</summary>
    public BoneJointDefinition? Joint { get; set; }
    /// <summary>What it strikes with this bone. Null: nothing.</summary>
    public PartBlow? Blow { get; set; }
}
