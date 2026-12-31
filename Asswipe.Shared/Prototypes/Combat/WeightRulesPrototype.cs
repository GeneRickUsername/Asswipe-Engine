using Asswipe.Shared.Items;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>What things weigh that say nothing about it themselves (<c>- type: weightRules</c>).</summary>
public sealed class WeightRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>Of an item by its size (kg).</summary>
    public float Small = 0.3f, Medium = 1.5f, Large = 4f, Huge = 10f;

    public float Of(ItemSize size) => size switch { ItemSize.Small => Small, ItemSize.Medium => Medium, ItemSize.Large => Large, _ => Huge };
}
