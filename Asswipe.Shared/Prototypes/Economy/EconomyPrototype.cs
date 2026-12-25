using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Economy;

/// <summary>What holds for all money (<c>- type: economy</c>).</summary>
public sealed class EconomyPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>What anything is worth that doesn't say.</summary>
    public WorthComponent Unpriced;
    /// <summary>Coins that are let go join a stack of the same this near (m).</summary>
    public float StackReach = 1.5f;
}
