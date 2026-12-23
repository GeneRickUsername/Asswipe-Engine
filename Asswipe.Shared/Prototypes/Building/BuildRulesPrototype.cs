using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Building;

/// <summary>How people build (<c>- type: buildRules</c>).</summary>
public sealed class BuildRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>How far (m) from the shoulders someone can work, and how high those are over the feet.</summary>
    public float Reach = 2.5f, Shoulders = 1.3f;
    /// <summary>Nothing new is begun this close (m) to a ship: it has to join it.</summary>
    public float Apart = 1.5f;
    /// <summary>How near (m) the cursor's line has to pass a loose part.</summary>
    public float PartRadius = 0.35f;
    /// <summary>What comes off goes onto a stack of the same thing this near (m).</summary>
    public float StackReach = 1.5f;
    /// <summary>What working with heat can set off (<c>startsWith</c> of a reaction).</summary>
    public string TorchStarts = "Spark";
    /// <summary>The entity of a ship someone begins.</summary>
    public string Grid = "BuiltGrid";
}
