using Asswipe.Shared.Combat;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The dice and the pain rule: pure rules on the shared random, no game needed.</summary>
public sealed class RollTests
{
    [Fact]
    public void PlainRollStaysInRange()
    {
        var random = new SharedRandom(12345u);
        var seen = new HashSet<int>();
        for (int i = 0; i < 4000; i++)
        {
            int roll = RollSystem.Roll(ref random, 20);
            Assert.InRange(roll, 1, 20);
            seen.Add(roll);
        }
        Assert.Equal(20, seen.Count);
    }

    [Fact]
    public void PenetratingRollOnlyAddsOnATopFace()
    {
        int penetrations = 0, chains = 0;
        const int Seeds = 20000;
        for (uint seed = 1; seed <= Seeds; seed++)
        {
            var first = new SharedRandom(seed);
            int die = RollSystem.Roll(ref first, 20);
            var random = new SharedRandom(seed);
            int total = RollSystem.RollPenetrating(ref random, 20, 6, out bool penetrated);
            if (die < 20)
            {
                Assert.False(penetrated);
                Assert.Equal(die, total);
                Assert.Equal(1u, random.Draws);
            }
            else
            {
                penetrated = penetrated && true;
                Assert.True(penetrated);
                Assert.True(total >= 20);
                penetrations++;
                if (total >= 25) chains++;
            }
        }
        // About one in twenty penetrates; a chain (the extra die shows a 6, +5, and rolls again) is rarer still.
        Assert.InRange(penetrations, Seeds * 3 / 100, Seeds * 7 / 100);
        Assert.True(chains > 0);
    }

    [Fact]
    public void ExtraDiceKeepAddingWhileTheyShowATopFace()
    {
        // Every extra die that shows a 6 adds 5 and rolls another: find a seed that chains twice and check the sum by hand.
        for (uint seed = 1; seed <= 400000; seed++)
        {
            var random = new SharedRandom(seed);
            int total = RollSystem.RollPenetrating(ref random, 20, 6, out bool penetrated);
            if (!penetrated || total < 30) continue;
            var replay = new SharedRandom(seed);
            int expected = RollSystem.Roll(ref replay, 20);
            int extra;
            do { extra = RollSystem.Roll(ref replay, 6); expected += extra - 1; } while (extra == 6);
            Assert.Equal(expected, total);
            Assert.Equal(replay.Draws, random.Draws);
            return;
        }
        Assert.Fail("no seed chained twice");
    }

    [Fact]
    public void ADieHundredPenetratesIntoATwentyThenSixes()
    {
        // d100p: a 100 rolls a d20 (add it minus one), a 20 on that rolls a d6 (minus one), and 6s roll d6s again.
        int checkedRuns = 0;
        for (uint seed = 1; seed <= 400000 && checkedRuns < 3; seed++)
        {
            var replay = new SharedRandom(seed);
            int expected = RollSystem.Roll(ref replay, 100);
            if (expected != 100) continue;
            int extra = RollSystem.Roll(ref replay, 20);
            expected += extra - 1;
            if (extra == 20)
            {
                do { extra = RollSystem.Roll(ref replay, 6); expected += extra - 1; } while (extra == 6);
            }
            var random = new SharedRandom(seed);
            int total = RollSystem.RollPenetrating(ref random, 100, out bool penetrated);
            Assert.True(penetrated);
            Assert.Equal(expected, total);
            Assert.Equal(replay.Draws, random.Draws);
            checkedRuns++;
        }
        Assert.Equal(3, checkedRuns);
    }

    [Fact]
    public void AnEndlessRunOfTopFacesStops()
    {
        // A one-sided die always shows its top face: the escape clause ends the run.
        var random = new SharedRandom(5u);
        int total = RollSystem.RollPenetrating(ref random, 1, out bool penetrated);
        Assert.True(penetrated);
        Assert.Equal(1, total);
    }

    [Fact]
    public void ABlowUnderTheThresholdNeverRolls()
    {
        var random = new SharedRandom(77u);
        var result = PainRule.Resolve(damage: 20f, threshold: 20.02f, line: 10.01f, ref random);
        Assert.Equal(PainOutcome.None, result.Outcome);
        Assert.Equal(0u, random.Draws);
    }

    [Fact]
    public void PainLastsFiveTimesTheDifferenceAndAKnockoutTenTimes()
    {
        int pain = 0, knockouts = 0, none = 0;
        for (uint seed = 1; seed <= 20000; seed++)
        {
            var random = new SharedRandom(seed);
            var result = PainRule.Resolve(damage: 21f, threshold: 20.02f, line: 10.01f, ref random);
            float difference = result.Roll - 10.01f;
            switch (result.Outcome)
            {
                case PainOutcome.None: none++; Assert.True(difference <= 0f); break;
                case PainOutcome.InPain: pain++; Assert.False(result.Penetrated); Assert.Equal(5f * difference, result.Seconds, 3); break;
                case PainOutcome.Unconscious: knockouts++; Assert.True(result.Penetrated); Assert.Equal(10f * difference, result.Seconds, 3); break;
            }
        }
        Assert.True(none > 0 && pain > 0 && knockouts > 0);
    }

    [Fact]
    public void EveryPointOverTheThresholdAddsOneToTheRoll()
    {
        var a = new SharedRandom(4242u);
        var b = new SharedRandom(4242u);
        var small = PainRule.Resolve(damage: 20.02f + 0.5f, threshold: 20.02f, line: 10.01f, ref a);
        var big = PainRule.Resolve(damage: 20.02f + 10.5f, threshold: 20.02f, line: 10.01f, ref b);
        Assert.Equal(10f, big.Roll - small.Roll, 3);
        // The bonus never decides penetration: the dice did.
        Assert.Equal(small.Penetrated, big.Penetrated);
    }

    [Fact]
    public void ToughBodiesHaveAHigherThresholdAndLine()
    {
        // The pain rule takes the numbers already worked out from Constitution (baseline 1001 gives 20.02 and 10.01).
        Assert.Equal(20.02f, 1001f * PainRule.ThresholdPerConstitution, 3);
        Assert.Equal(10.01f, 1001f * PainRule.LinePerConstitution, 3);
    }
}
