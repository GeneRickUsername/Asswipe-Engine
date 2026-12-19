using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// A pose graph shared by a family of weapons (<c>- type: combatGraph</c>): every two-handed hammer fights from the hammer graph
/// and differs only in its stats. A weapon's <c>CombatWeapon</c> component names the graph with <c>graph: &lt;id&gt;</c>; the loader
/// builds a fresh copy of the nodes for each weapon (the nodes are resolved per weapon).
/// </summary>
public sealed class CombatGraphPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>The graph's nodes exactly as a weapon's <c>poseGraph</c> lists them.</summary>
    public List<object> PoseGraph = new();

    /// <summary>The flat penalty (zero or negative) on attack, defense and speed until a fighter is proficient in this moveset.</summary>
    public int MovesetPenalty;
}
