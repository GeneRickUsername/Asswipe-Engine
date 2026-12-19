using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Skills;

/// <summary>
/// A character's skills (<c>- type: Skills</c>): the mastery (0 to 100) of each <see cref="SkillPrototype"/> it has, and the
/// experience gathered towards the next improvement roll. A skill that is not listed is unskilled.
/// </summary>
public struct SkillsComponent : IComponent
{
    /// <summary>Mastery (0 to 100) by skill.</summary>
    public Dictionary<ProtoId<SkillPrototype>, int> Skills { get; set; } = new();
    /// <summary>Experience gathered by skill since its last improvement roll.</summary>
    public Dictionary<ProtoId<SkillPrototype>, int> CurrentExperience { get; set; } = new();
    public SkillsComponent() { }

    public readonly int MasteryOf(ProtoId<SkillPrototype> skill) => Skills != null && Skills.TryGetValue(skill, out var m) ? m : 0;
    public readonly int ExperienceOf(ProtoId<SkillPrototype> skill) => CurrentExperience != null && CurrentExperience.TryGetValue(skill, out var x) ? x : 0;
}


