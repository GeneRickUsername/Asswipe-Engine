using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>A kind of wound (<c>- type: wound</c>): what makes it and how it heals.</summary>
public sealed class WoundPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;
    public string Name = string.Empty;

    /// <summary>What a blow must do to leave one. Null: blows never do.</summary>
    public WoundKind? From;
    /// <summary>A blow of less damage leaves something else instead.</summary>
    public float AtLeast;
    /// <summary>On a body with layers, it is a layer of this material breaking, and takes the harm that layer took. The
    /// damage, chance and kind above don't matter then.</summary>
    public ProtoId<LayerMaterialPrototype> Breaks;
    /// <summary>How often a blow that could leave it does (0..1), and how much of the damage is its. The rest is an ordinary wound.</summary>
    public float Chance = 1f, Share = 1f;
    /// <summary>Bones (without their side) that can get it. Empty: all.</summary>
    public List<string> Bones = [];

    /// <summary>The skin is open: it bleeds, takes in dirt, and has to be closed to heal at full speed.</summary>
    public bool Open;
    /// <summary>It heals without help...</summary>
    public bool Heals = true;
    /// <summary>...as long as it is no deeper than this (m).</summary>
    public float HealsAbove = float.MaxValue;
    /// <summary>How deep it goes (m) for each point of damage.</summary>
    public float DepthPerDamage;
    /// <summary>How dirty (0..1) it is from the start.</summary>
    public float Dirt;

    public bool Fits(WoundKind kind, string bone, float damage) => From == kind && damage >= AtLeast && On(bone);

    public bool On(string bone) => Bones.Count == 0 || Bones.Contains(LimbConditionComponent.WithoutSide(bone));
}
