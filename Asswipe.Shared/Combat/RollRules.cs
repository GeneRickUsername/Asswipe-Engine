using Asswipe.Engine;
using Asswipe.Shared.Events.Roll;

namespace Asswipe.Shared.Combat;

/// <summary>The default dice and modifiers, and the event that lets them be changed.</summary>
public static class RollRules
{
    public static Die DieOf(RollKind kind) => kind switch
    {
        RollKind.Skill or RollKind.SkillResist or RollKind.SkillCheck => Die.D100,
        RollKind.SkillImprove => Die.D12, // by skill level: pass SkillRules.ImproveSides
        RollKind.Pain or RollKind.Oxygen => Die.Pain,
        RollKind.Fumble => Die.D1000,
        _ => Die.D20,
    };

    public static int ModifierOf(RollKind kind) => kind == RollKind.Defense ? -CombatRoll.DefenseHandicap : 0;

    /// <summary>
    /// What <paramref name="roller"/> rolls: the default die and modifier (or the ones given) and its bonus, after a
    /// <see cref="RollEvent"/>. <paramref name="subject"/> is the skill or ability rolled.
    /// </summary>
    public static DiceRoll For(Entity roller, Entity other, RollKind kind, int bonus = 0, int? modifier = null,
        Die? die = null, string? subject = null)
    {
        var ev = new RollEvent(roller, other, kind, die ?? DieOf(kind), modifier ?? ModifierOf(kind), bonus, subject);
        EventBus.Raise(roller, ref ev, broadcast: true);
        return ev.Dice;
    }
}
