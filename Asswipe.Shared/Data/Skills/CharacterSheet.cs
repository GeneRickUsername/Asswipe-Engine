using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Data.Skills;

/// <summary>Everything a character is good at, in words: always the same five sections, in the same order.</summary>
public static class CharacterSheet
{
    /// <param name="skills">Every skill there is. The ones the character never learnt are listed as unskilled.</param>
    public static List<SheetSection> Of(Entity who, IEnumerable<SkillPrototype> skills) =>
    [
        new("Attributes", Attributes(who)),
        new("Skills", Skills(who, skills)),
        new("Talents", Talents(who)),
        new("Proficiencies", Proficiencies(who)),
        new("Specializations", Specializations(who)),
    ];

    /// <summary>"PoisonResist" and "poison_resist" as "Poison resist".</summary>
    public static string Words(string id)
    {
        var text = new System.Text.StringBuilder(id.Length + 4);
        for (int i = 0; i < id.Length; i++)
        {
            char c = id[i] is '_' or '-' ? ' ' : id[i];
            bool starts = char.IsUpper(c) && i > 0 && char.IsLower(id[i - 1]);
            if (starts) text.Append(' ');
            text.Append(text.Length == 0 ? char.ToUpperInvariant(c) : starts ? char.ToLowerInvariant(c) : c);
        }
        return text.ToString();
    }

    private static List<SheetEntry> Attributes(Entity who)
    {
        if (!who.Has<AttributesComponent>()) return [];
        var a = who.Get<AttributesComponent>();
        return
        [
            new("Strength", Score(a.Strength), $"Lifts {AttributesComponent.DeadliftPounds(a.Strength):0} lb and hits {a.StrengthScale:0.00} times as hard as normal."),
            new("Agility", Score(a.Agility), $"Attacks, guards and steps {a.AgilityScale:0.00} times as fast as normal."),
            new("Constitution", Score(a.Constitution), $"Stands {a.ConstitutionScale:0.00} times the pain and organ damage of normal."),
        ];
        static string Score(int score) => $"{score} / {AttributesComponent.Baseline}";
    }

    private static List<SheetEntry> Skills(Entity who, IEnumerable<SkillPrototype> skills)
    {
        var own = who.Has<SkillsComponent>() ? who.Get<SkillsComponent>() : new SkillsComponent();
        return skills.Select(s => (Skill: s, Mastery: own.MasteryOf(s.ID)))
            .OrderByDescending(s => s.Mastery).ThenBy(s => NameOf(s.Skill), StringComparer.Ordinal)
            .Select(s => new SheetEntry(NameOf(s.Skill), $"{s.Mastery}  {SkillRules.LevelOf(s.Mastery)}", s.Mastery >= SkillRules.MaxMastery
                ? "Mastered. It can't get any better."
                : $"{Math.Min(own.ExperienceOf(s.Skill.ID), s.Skill.ExperienceCost)} of {s.Skill.ExperienceCost} experience to the next improvement roll."))
            .ToList();
        static string NameOf(SkillPrototype skill) => skill.Name.Length > 0 ? skill.Name : Words(skill.ID);
    }

    private static List<SheetEntry> Talents(Entity who)
    {
        if (!who.Has<TalentsComponent>() || who.Get<TalentsComponent>().Talents is not { } talents) return [];
        return talents.Where(t => t.Value != 0).OrderBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => new SheetEntry(Words(t.Key), $"{t.Value}", $"Adds {t.Value:+0;-0} to every roll it counts for.")).ToList();
    }

    private static List<SheetEntry> Proficiencies(Entity who)
    {
        if (!who.Has<ProficienciesComponent>() || who.Get<ProficienciesComponent>().Proficient is not { } known) return [];
        return known.Distinct().Order(StringComparer.Ordinal).Select(p => new SheetEntry(Words(p), "", "No penalty to attack, defense and speed.")).ToList();
    }

    private static List<SheetEntry> Specializations(Entity who)
    {
        var list = new List<SheetEntry>();
        if (who.Has<ProficienciesComponent>() && who.Get<ProficienciesComponent>().Specializations is { } weapons)
            foreach (var (weapon, s) in weapons.OrderBy(w => w.Key, StringComparer.Ordinal))
                if (s.Attack != 0 || s.Defense != 0 || s.Speed != 0)
                    list.Add(new(Words(weapon), $"{s.Attack} / {s.Defense} / {s.Speed}", $"Attack {s.Attack}, defense {s.Defense}, speed {s.Speed}."));
        if (who.Has<BuilderComponent>()) Branches(list, "Building", who.Get<BuilderComponent>().Points);
        if (who.Has<MedicComponent>()) Branches(list, "Medicine", who.Get<MedicComponent>().Points);
        return list;
    }

    private static void Branches<T>(List<SheetEntry> list, string craft, Dictionary<T, int>? points) where T : struct, Enum
    {
        if (points == null) return;
        foreach (var (branch, spent) in points.OrderBy(p => p.Key))
            if (spent > 0) list.Add(new($"{craft}: {Words(branch.ToString()).ToLowerInvariant()}", $"{spent}", $"{craft} work of this kind goes better with every point."));
    }
}
