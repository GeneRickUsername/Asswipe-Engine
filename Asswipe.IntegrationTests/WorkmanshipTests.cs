using Asswipe.Shared.Combat;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Prototypes.Building;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>How well things are made: the chances the design promises, and what a step teaches.</summary>
public sealed class WorkmanshipTests
{
    private static readonly WorkmanshipPrototype Rules = new();

    /// <summary>Shares in percent, as in the design's table.</summary>
    [Theory]
    [InlineData(0, 90, 0, 1, 99, 0, 0)]
    [InlineData(0, 40, 31, 20, 49, 0, 0)]
    [InlineData(0, 0, 71, 20, 9, 0, 0)]
    [InlineData(40, 0, 31, 20, 49, 0, 0)]
    [InlineData(65, 0, 6, 20, 74, 0, 0)]
    [InlineData(82, 0, 0, 9, 19, 72, 0)]
    [InlineData(95, 0, 0, 1, 14, 10, 75)]
    public void TheChancesAreAsDesigned(int mastery, int difficulty, int scrap, int poor, int normal, int superior, int masterwork)
    {
        var random = new SharedRandom(12345);
        var die = new DiceRoll(Die.D100);
        int[] counts = new int[5];
        const int rolls = 40000;
        for (int i = 0; i < rolls; i++)
            counts[Workmanship.Of(mastery + difficulty, die.Roll(ref random), mastery, Rules) switch { null => 0, < 0 => 1, 0 => 2, 1 => 3, _ => 4 }]++;
        int[] expected = [scrap, poor, normal, superior, masterwork];
        for (int i = 0; i < 5; i++) Assert.True(Math.Abs(counts[i] * 100.0 / rolls - expected[i]) < 1.6, $"{i}: {counts[i] * 100.0 / rolls:0.0}% instead of {expected[i]}%");
    }

    [Fact]
    public void EasyStepsStopTeaching()
    {
        Assert.Equal(1, Workmanship.Experience(0, 90, Rules));
        Assert.Equal(0, Workmanship.Experience(20, 90, Rules));
        Assert.Equal(6, Workmanship.Experience(20, 40, Rules));
        Assert.Equal(11, Workmanship.Experience(100, -10, Rules));
    }

    [Theory]
    [InlineData(25, 0)]
    [InlineData(26, 1)]
    [InlineData(51, 2)]
    [InlineData(76, 3)]
    [InlineData(88, 4)]
    public void EachLevelFromAverageGivesAPoint(int mastery, int points) => Assert.Equal(points, Workmanship.PointsEarned(mastery));
}
