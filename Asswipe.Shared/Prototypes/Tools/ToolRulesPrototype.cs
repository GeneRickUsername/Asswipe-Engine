using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Tools;

/// <summary>What a better or worse tool is worth (<c>- type: toolRules</c>).</summary>
public sealed class ToolRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>What each point over or under what a step needs is worth on the roll, and at most for all extra points.</summary>
    public int PerPoint = 10, MostExtra = 20;
    /// <summary>Further under than this, the tool can't do it.</summary>
    public int MostUnder = 2;
    /// <summary>What each point of the tool's own quality is worth.</summary>
    public int PerQuality = 5;
    /// <summary>Share of the time that each point on the roll saves, and the least share that is left.</summary>
    public float FasterPerBonus = 0.02f, Fastest = 0.5f;

    /// <summary>What a bare hand can do.</summary>
    public Dictionary<ToolRating, int> BareHand = new();
}
