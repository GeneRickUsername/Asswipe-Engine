using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Building;

/// <summary>How the construction skill decides how well things are made (<c>- type: workmanship</c>).</summary>
public sealed class WorkmanshipPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>The skill that is rolled.</summary>
    public string Skill = "Construction";
    /// <summary>At most this much over or under the roll, and the step is ruined, shoddy or inferior.</summary>
    public int ScrapAt = -30, ShoddyAt = -20, InferiorAt = -10;
    /// <summary>At least this much, and it is superior or a masterwork, for those who can make one.</summary>
    public int SuperiorFrom = 10, MasterworkFrom = 20;
    /// <summary>What a specialization point adds to its branch, and most points in one.</summary>
    public int PerPoint = 5, MostPoints = 3;
    /// <summary>A step only teaches while mastery and its difficulty add up to less than this.</summary>
    public int TeachesBelow = 110;
    /// <summary>One experience for each this much a step is under 100.</summary>
    public int DifficultyPerExperience = 10;
}
