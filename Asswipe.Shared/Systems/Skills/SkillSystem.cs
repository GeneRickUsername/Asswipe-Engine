using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Events.Roll;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Systems.Skills;

/// <summary>Rolls skill checks, and lets whoever used a skill learn from it. Only whoever runs the world may call it.</summary>
public sealed class SkillSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private SharedRandom _random = new((uint)Random.Shared.Next(1, int.MaxValue));

    /// <summary>Rolls against someone's own skill, shows it, and gives them experience, however it went. May add components to them.</summary>
    /// <param name="difficulty">Moves the roll, as a <see cref="TaskDifficulty"/> does.</param>
    public bool Check(Entity actor, ProtoId<SkillPrototype> skill, int difficulty)
    {
        int target = TargetOf(actor, skill);
        bool passed = SkillRules.Check(ref _random, target, RollRules.For(actor, Entity.Null, RollKind.SkillCheck, modifier: difficulty, subject: skill), out int roll);
        var shown = new ContestRollEvent { Kind = ContestKind.Skill, First = actor, FirstValue = roll, SecondValue = target };
        EventBus.Send(ref shown);
        Practice(actor, skill, SkillRules.Experience(difficulty));
        return passed;
    }

    /// <summary>What a check has to come in under.</summary>
    public int TargetOf(Entity actor, ProtoId<SkillPrototype> skill)
    {
        int mastery = actor.Has<SkillsComponent>() ? actor.Get<SkillsComponent>().MasteryOf(skill) : 0;
        if (Proto.TryIndex<SkillPrototype>(skill) is not { Abilities.Count: > 0 } known) return mastery;
        int abilityMod = known.Abilities.Min(a => AbilityContest.ModifierOf(actor, a));
        if (!known.Universal) return mastery + abilityMod;
        var scores = actor.Has<AttributesComponent>() ? actor.Get<AttributesComponent>() : new AttributesComponent();
        int universalBase = SkillRules.UniversalTarget(known.Abilities.Min(a => a == Ability.Strength ? scores.Strength : scores.Agility));
        return mastery > 0 ? Math.Max(mastery + abilityMod, universalBase) : universalBase;
    }

    /// <summary>After a pickpocket's roll: the thief and their mark both used a skill.</summary>
    public void PracticePickpocket(Entity thief, Entity owner)
    {
        Practice(thief, "Pickpocket", SkillRules.Experience((int)TaskDifficulty.Difficult));
        Practice(owner, "Observation", SkillRules.Experience((int)TaskDifficulty.Difficult));
    }

    /// <summary>Gives experience, and improves the skill once there is enough of it. May add a component to them.</summary>
    public void Practice(Entity actor, ProtoId<SkillPrototype> skill, int experience)
    {
        if (experience <= 0) return;
        if (!actor.Has<SkillsComponent>()) AddComponent(actor, new SkillsComponent());
        var skills = actor.Get<SkillsComponent>();
        int mastery = skills.MasteryOf(skill), gathered = skills.ExperienceOf(skill) + experience;
        if (Proto.TryIndex<SkillPrototype>(skill) is { } known)
        {
            var die = RollRules.For(actor, Entity.Null, RollKind.SkillImprove, die: new Die(SkillRules.ImproveSides(mastery)), subject: skill);
            SkillRules.TryImprove(ref _random, ref mastery, ref gathered, known.ExperienceCost, die);
        }
        (skills.Skills ??= new())[skill] = mastery;
        (skills.CurrentExperience ??= new())[skill] = gathered;
        actor.Set(skills);
        DirtyReliable<SkillsComponent>(actor);
    }
}
