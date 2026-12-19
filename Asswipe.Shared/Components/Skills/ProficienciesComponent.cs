using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Skills;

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

