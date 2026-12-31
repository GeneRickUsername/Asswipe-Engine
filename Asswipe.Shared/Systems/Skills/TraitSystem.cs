using System.Reflection;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Data.Skills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Systems.Skills;

/// <summary>
/// Changes any skill, talent or attribute of a character by name. Skills come from the <see cref="SkillPrototype"/>s and
/// attributes from the fields of <see cref="AttributesComponent"/>, so new ones work here by themselves. Talents have no list:
/// any name makes one. Case, spaces, "_" and "-" in a name don't matter. Only whoever runs the world may call it.
/// </summary>
public sealed class TraitSystem : EntitySystem
{
    public const int MaxTalent = 100;
    private const int MaxName = 48;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private static readonly FieldInfo[] Scores = typeof(AttributesComponent).GetFields(BindingFlags.Public | BindingFlags.Instance)
        .Where(f => f.FieldType == typeof(int)).ToArray();

    /// <summary>May add a component to them. False when it can't be done, and <paramref name="said"/> is why.</summary>
    public bool Change(Entity who, in TraitChange change, out string said)
    {
        said = "That is not a character.";
        if (!who.IsAlive() || !who.Has<CombatMovementComponent>()) return false;
        said = "There is no such change.";
        if (!Enum.IsDefined(change.Mode)) return false;
        return change.Kind switch
        {
            TraitKind.Skill => ChangeSkill(who, change, out said),
            TraitKind.Talent => ChangeTalent(who, change, out said),
            TraitKind.Attribute => ChangeAttribute(who, change, out said),
            _ => false,
        };
    }

    private bool ChangeSkill(Entity who, TraitChange change, out string said)
    {
        string key = Key(change.Name);
        var all = Proto.EnumeratePrototypes<SkillPrototype>().ToList();
        if (all.FirstOrDefault(s => Key(s.ID) == key || Key(s.Name) == key) is not { } skill)
        {
            said = $"There is no such skill. There are: {string.Join(", ", all.Select(s => s.ID).Order(StringComparer.Ordinal))}.";
            return false;
        }
        var skills = who.Has<SkillsComponent>() ? who.Get<SkillsComponent>() : new SkillsComponent();
        int was = skills.MasteryOf(skill.ID), now = Next(was, change, 0, SkillRules.MaxMastery);
        skills.Skills = new Dictionary<ProtoId<SkillPrototype>, int>(skills.Skills ?? new()) { [skill.ID] = now };
        Put(who, skills);
        said = $"{(skill.Name.Length > 0 ? skill.Name : CharacterSheet.Words(skill.ID))}: {was} to {now} ({SkillRules.LevelOf(now)}).";
        return true;
    }

    private bool ChangeTalent(Entity who, TraitChange change, out string said)
    {
        string key = Key(change.Name);
        if (key.Length is 0 or > MaxName || !key.All(char.IsLetterOrDigit))
        {
            said = $"A talent's name is letters and numbers, at most {MaxName}.";
            return false;
        }
        var talents = who.Has<TalentsComponent>() ? who.Get<TalentsComponent>() : new TalentsComponent();
        var levels = new Dictionary<string, int>(talents.Talents ?? new());
        string id = levels.Keys.FirstOrDefault(t => Key(t) == key) ?? Id(change.Name);
        int was = talents.BonusFor(id), now = Next(was, change, 0, MaxTalent);
        if (now == 0) levels.Remove(id);
        else levels[id] = now;
        talents.Talents = levels;
        Put(who, talents);
        said = $"{CharacterSheet.Words(id)}: {was} to {now}.";
        return true;
    }

    private bool ChangeAttribute(Entity who, TraitChange change, out string said)
    {
        string key = Key(change.Name);
        if (Scores.FirstOrDefault(f => Key(f.Name) == key) is not { } score)
        {
            said = $"There is no such attribute. There are: {string.Join(", ", Scores.Select(f => f.Name))}.";
            return false;
        }
        if (change.Mode != TraitChangeMode.Shift) { said = "An attribute is shifted up or down by a number."; return false; }
        object scores = who.Has<AttributesComponent>() ? who.Get<AttributesComponent>() : new AttributesComponent();
        int was = (int)score.GetValue(scores)!, now = Next(was, change, SkillRules.AbilityFloor, SkillRules.AbilityCeiling);
        score.SetValue(scores, now);
        Put(who, (AttributesComponent)scores);
        said = $"{score.Name}: {was} to {now}{(now == (long)was + change.Amount ? "" : $" (it stays within {SkillRules.AbilityFloor} and {SkillRules.AbilityCeiling})")}.";
        return true;
    }

    private static int Next(int was, in TraitChange change, int least, int most) => (int)Math.Clamp(change.Mode switch
    {
        TraitChangeMode.Learn => Math.Max(1, was),
        TraitChangeMode.Set => change.Amount,
        _ => (long)was + change.Amount,
    }, least, most);

    private void Put<T>(Entity who, T component) where T : struct, IComponent
    {
        if (who.Has<T>()) who.Set(component);
        else AddComponent(who, component);
        DirtyReliable<T>(who);
    }

    private static string Key(string name) => string.Concat(name.Where(c => c is not (' ' or '_' or '-'))).ToLowerInvariant();

    /// <summary>"poison resist" as "PoisonResist", the way talents are named in prototypes and code.</summary>
    private static string Id(string name) =>
        string.Concat(name.Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
}
