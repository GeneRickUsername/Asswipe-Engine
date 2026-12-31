using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Skills;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The attack and defense roll-off, skills and proficiencies: pure rules on the shared random.</summary>
public sealed class SkillRulesTests
{
    [Fact]
    public void TheDefenderWinsTiesAndFumblesFollowTheRules()
    {
        var seen = new HashSet<RollOutcome>();
        for (uint seed = 1; seed <= 60000; seed++)
        {
            var random = new SharedRandom(seed);
            var r = CombatRoll.Resolve(ref random);
            seen.Add(r.Outcome);
            bool lands = r.AttackRoll > r.DefenseRoll;
            switch (r.Outcome)
            {
                case RollOutcome.Hit or RollOutcome.CriticalHit:
                    Assert.True(lands); Assert.NotEqual(1, r.AttackFirstDie); break;
                case RollOutcome.Defended or RollOutcome.CriticalDefense:
                    Assert.False(lands); break;
                case RollOutcome.AttackMissed:
                    Assert.Equal(1, r.AttackFirstDie); Assert.True(lands); Assert.False(r.Lands); break;
                case RollOutcome.AttackerFumble:
                    Assert.Equal(1, r.AttackFirstDie); Assert.False(lands); Assert.True(r.FumbleScore >= (r.DefenseRoll - r.AttackRoll) * CombatRoll.FumbleMarginScale + 1); break;
                case RollOutcome.DefenderFumble:
                    Assert.Equal(1, r.DefenseFirstDie); Assert.True(lands); Assert.True(r.Lands); break;
                case RollOutcome.BothFumble:
                    Assert.Equal(1, r.AttackFirstDie); Assert.Equal(1, r.DefenseFirstDie); Assert.False(r.Lands); break;
            }
        }
        foreach (var o in Enum.GetValues<RollOutcome>()) Assert.Contains(o, seen);
    }

    [Fact]
    public void CritsDoubleSpeedAndNearCriticalsGiveTheirModifiers()
    {
        bool near = false, crit = false, critDefense = false;
        for (uint seed = 1; seed <= 200000 && !(near && crit && critDefense); seed++)
        {
            var random = new SharedRandom(seed);
            var r = CombatRoll.Resolve(ref random);
            if (r.Outcome == RollOutcome.CriticalHit) { Assert.Equal(2f, r.AttackSpeed); crit = true; }
            if (r.Outcome == RollOutcome.CriticalDefense) { Assert.Equal(2f, r.DefenseSpeed); critDefense = true; }
            if (r.AttackFirstDie == 19 && r.Outcome is RollOutcome.Hit or RollOutcome.Defended) { Assert.Equal(1.2f, r.AttackSpeed); near = true; }
            if (r.DefenseFirstDie == 19 && r.Outcome == RollOutcome.Defended) Assert.Equal(1.5f, r.DefenseSpeed);
        }
        Assert.True(near && crit && critDefense);
    }

    [Fact]
    public void TheDefenseRollCarriesTheHandicap()
    {
        // The same dice with no handicap would be 6 higher: attack and defense rolls differ by it on equal first dice.
        var random = new SharedRandom(7u);
        var a = RollSystem.RollPenetrating(ref random, 20, out _);
        var d = RollSystem.RollPenetrating(ref random, 20, out _);
        var replay = new SharedRandom(7u);
        var r = CombatRoll.Resolve(ref replay);
        Assert.Equal(a, r.AttackRoll);
        Assert.Equal(d - CombatRoll.DefenseHandicap, r.DefenseRoll);
    }

    [Theory]
    [InlineData(0, SkillLevel.Unskilled, 12)]
    [InlineData(1, SkillLevel.Novice, 12)]
    [InlineData(25, SkillLevel.Novice, 12)]
    [InlineData(26, SkillLevel.Average, 8)]
    [InlineData(50, SkillLevel.Average, 8)]
    [InlineData(51, SkillLevel.Advanced, 6)]
    [InlineData(75, SkillLevel.Advanced, 6)]
    [InlineData(76, SkillLevel.Expert, 4)]
    [InlineData(87, SkillLevel.Expert, 4)]
    [InlineData(88, SkillLevel.Master, 3)]
    [InlineData(100, SkillLevel.Master, 3)]
    public void SkillLevelsAndTheirImprovementDice(int mastery, SkillLevel level, int die)
    {
        Assert.Equal(level, SkillRules.LevelOf(mastery));
        Assert.Equal(die, SkillRules.ImproveSides(mastery));
    }

    [Fact]
    public void AbilityModifierRunsMinusFiveToFive()
    {
        Assert.Equal(-5, SkillRules.AbilityModifier(101));
        Assert.Equal(5, SkillRules.AbilityModifier(2201));
        Assert.Equal(0, SkillRules.AbilityModifier(1151));
        Assert.Equal(-5, SkillRules.AbilityModifier(0));
        Assert.Equal(5, SkillRules.AbilityModifier(9999));
        Assert.Equal(1, SkillRules.UniversalTarget(101));
        Assert.Equal(22, SkillRules.UniversalTarget(2201));
    }

    [Fact]
    public void ChecksSucceedUnderTheTargetAndDifficultyMovesTheRoll()
    {
        // A trivial task is rolled at -90, so even a target of 22 passes unless the d100p penetrates.
        int trivialPasses = 0, veryDifficultPasses = 0;
        for (uint seed = 1; seed <= 4000; seed++)
        {
            var a = new SharedRandom(seed);
            if (SkillRules.Check(ref a, 22, TaskDifficulty.Trivial, out int rollA)) { trivialPasses++; Assert.True(rollA < 22); }
            var b = new SharedRandom(seed);
            if (SkillRules.Check(ref b, 22, TaskDifficulty.VeryDifficult, out int rollB)) veryDifficultPasses++;
        }
        Assert.True(trivialPasses > 3500);
        Assert.True(veryDifficultPasses < 700);
    }

    [Theory]
    [InlineData(3f, 1f, 0f)]
    [InlineData(13f, 1f, 20f)]
    [InlineData(13f, 2f, 7f)]
    [InlineData(13f, 0.5f, 46f)]
    public void LoadsAreLighterForTheStrong(float kilograms, float strength, float harder) =>
        Assert.Equal(harder, new Asswipe.Shared.Prototypes.Movement.SwimRulesPrototype().Burden(kilograms, strength), 0.01f);

    [Theory]
    [InlineData(TaskDifficulty.Trivial, 1)]
    [InlineData(TaskDifficulty.Easy, 2)]
    [InlineData(TaskDifficulty.Difficult, 10)]
    [InlineData(TaskDifficulty.VeryDifficult, 11)]
    public void HarderTasksTeachMore(TaskDifficulty difficulty, int experience) => Assert.Equal(experience, SkillRules.Experience((int)difficulty));

    [Fact]
    public void ExperienceIsSpentOnTheImprovementRollAndTheSurplusKept()
    {
        var random = new SharedRandom(11u);
        int mastery = 30, experience = 9;
        Assert.Equal(0, SkillRules.TryImprove(ref random, ref mastery, ref experience, gap: 10));
        Assert.Equal(30, mastery);
        experience = 40;
        int gain = SkillRules.TryImprove(ref random, ref mastery, ref experience, gap: 10);
        Assert.True(gain >= 1);
        Assert.Equal(30 + gain, mastery);
        Assert.Equal(30, experience); // gap (10) spent, surplus (30) kept
        int full = 100, xp = 500;
        Assert.Equal(0, SkillRules.TryImprove(ref random, ref full, ref xp, 10));
    }

    [Fact]
    public void SpeedSpecializationShavesTimeDownToTheMinimum()
    {
        Assert.Equal(0.4f, SkillRules.ShavedTime(0.5f, 1, 0.2f), 3);
        Assert.Equal(0.2f, SkillRules.ShavedTime(0.5f, 9, 0.2f), 3);
        Assert.Equal(0.1f, SkillRules.ShavedTime(0.1f, 3, 0.2f), 3); // already faster than the minimum: untouched
    }

    [Fact]
    public void ProficiencyRemovesThePenaltyAndTalentsAddTheirLevel()
    {
        var p = new ProficienciesComponent();
        p.Proficient.Add("Sword");
        p.Specializations["Sword"] = new Specialization { Attack = 2, Speed = 3 };
        Assert.Equal(0, p.PenaltyFor("Sword", -4));
        Assert.Equal(-4, p.PenaltyFor("Hammer", -4));
        Assert.Equal(2, p.SpecializationOf("Sword").Attack);
        Assert.Equal(0, p.SpecializationOf("Hammer").Speed);
        var t = new TalentsComponent();
        t.Talents["PoisonResist"] = 3;
        Assert.Equal(3, t.BonusFor("PoisonResist"));
        Assert.Equal(0, t.BonusFor("ToughAsNails"));
        var s = new SkillsComponent();
        s.Skills["Listening"] = 40;
        Assert.Equal(40, s.MasteryOf("Listening"));
        Assert.Equal(0, s.MasteryOf("Sneak"));
    }
}
