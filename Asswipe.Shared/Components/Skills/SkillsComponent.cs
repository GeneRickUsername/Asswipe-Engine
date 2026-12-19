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

/// <summary>A fighter's proficiencies and specializations (<c>- type: Proficiencies</c>).</summary>
public struct ProficienciesComponent : IComponent
{
    /// <summary>Movesets or weapons the fighter is proficient in (no penalty).</summary>
    public List<string> Proficient { get; set; } = new();
    /// <summary>Specializations by moveset or weapon (a fighter must be proficient to buy one).</summary>
    public Dictionary<string, Specialization> Specializations { get; set; } = new();
    public ProficienciesComponent() { }

    public readonly bool IsProficient(string moveset) => Proficient != null && Proficient.Contains(moveset);

    /// <summary>The flat penalty (a negative number the moveset sets) that applies to attack, defense and speed: none when proficient.</summary>
    public readonly int PenaltyFor(string moveset, int movesetPenalty) => IsProficient(moveset) ? 0 : movesetPenalty;

    public readonly Specialization SpecializationOf(string moveset) =>
        Specializations != null && Specializations.TryGetValue(moveset, out var s) ? s : default;
}

/// <summary>Attack and defense are additive bonuses; speed shaves 0.10 s off a timer per point.</summary>
public struct Specialization
{
    public int Attack { get; set; }
    public int Defense { get; set; }
    public int Speed { get; set; }
}

/// <summary>A fighter's talents (<c>- type: Talents</c>): a level per named talent. A talent modifies behavior through events,
/// for example poison resist 3 gives +3 when resisting poison.</summary>
public struct TalentsComponent : IComponent
{
    public Dictionary<string, int> Talents { get; set; } = new();
    public TalentsComponent() { }

    /// <summary>The bonus the named talent gives (its level; 0 when the fighter does not have it).</summary>
    public readonly int BonusFor(string talent) => Talents != null && Talents.TryGetValue(talent, out var level) ? level : 0;
}
