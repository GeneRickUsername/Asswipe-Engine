using Asswipe.Shared.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// A kind of harm (<c>- type: damage</c>): crushing, piercing, hacking. What it does to each layer of a body is up to the
/// layer's material (<see cref="Body.LayerMaterialPrototype"/>). How a hit arrives is <see cref="DamageType"/>.
/// </summary>
public sealed class DamagePrototype : IPrototype
{
    /// <summary>What a blow does that armor stopped, or that a bullet does to what it shatters.</summary>
    public const string Crushing = "Crushing";

    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;
    public string Name = string.Empty;

    /// <summary>The marks it leaves on the skin, and whether it opens it.</summary>
    public WoundKind Wound = WoundKind.Crushing;
    /// <summary>How much it bleeds and hurts, against other harm that leaves the same marks.</summary>
    public float Bleeds = 1f, Pain = 1f;
    /// <summary>Area of a blow of this kind where it lands (mm²). A layer with bigger gaps can miss it.</summary>
    public float AreaMm2 = 2000f;
    /// <summary>Share of a blow that goes on as crushing when something hard stops it.</summary>
    public float Crushes = 0.5f;
    /// <summary>It can cut an arm or leg off (<see cref="Body.BodyPartPrototype.ComesOff"/>).</summary>
    public bool Severs;
}
