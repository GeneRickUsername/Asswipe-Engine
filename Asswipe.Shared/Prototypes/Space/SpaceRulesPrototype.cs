using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Space;

/// <summary>How spaces lie next to each other (<c>- type: spaceRules</c>).</summary>
public sealed class SpaceRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>Between the middles of two spaces (m).</summary>
    public double Apart = 8000;
}
