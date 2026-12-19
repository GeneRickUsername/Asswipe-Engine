using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// One skill (<c>- type: skill</c>): listening, sneaking, pickpocketing. A character's mastery of it is stored in its
/// <see cref="Asswipe.Shared.Components.Skills.SkillsComponent"/> by this prototype's id.
/// <code>
/// - type: skill
///   id: Pickpocket
///   abilities: [Agility]
///   universal: false
///   experienceCost: 100
/// </code>
/// </summary>
public sealed class SkillPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Shown in readouts.</summary>
    public string Name = string.Empty;

    /// <summary>The abilities the skill is built off: the worst of their scores gives its modifier (or a universal skill's target).</summary>
    public List<Ability> Abilities = new();

    /// <summary>Anyone can use it without training (rolled against the worst relevant ability); otherwise it must be learnt.</summary>
    public bool Universal;

    /// <summary>Experience that must be gathered before the skill rolls to improve; the roll spends this much.</summary>
    public int ExperienceCost = 100;
}
