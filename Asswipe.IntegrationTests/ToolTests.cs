using Arch.Core.Extensions;
using Asswipe.Shared.Components.Tools;
using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Tools;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Tool ratings: what an item can do, how well, and that the shipped tools do their jobs.</summary>
public sealed class ToolTests
{
    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Tools"));
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities"));
        return protos;
    });

    private static ToolRulesPrototype Rules => Loaded.Value.Index<ToolRulesPrototype>(ToolRulesPrototype.DefaultId);

    private static Dictionary<ToolRating, int> Rated(params (ToolRating, int)[] ratings) => ratings.ToDictionary(r => r.Item1, r => r.Item2);

    private static ToolFit Fit(string item, string step)
    {
        var entity = Loaded.Value.SpawnFromPrototype(item);
        Assert.True(entity.Has<ToolComponent>(), $"{item} has no ratings");
        return ToolFit.Of(entity.Get<ToolComponent>().Ratings, Loaded.Value.Index<ToolStepPrototype>(step).Needs, Rules);
    }

    [Fact]
    public void EachPointCountsTenAndExtraOnesAtMostTwenty()
    {
        var needs = Rated((ToolRating.Sawing, 3), (ToolRating.Precision, 2));
        ToolFit Of(int sawing, int precision, int quality = 0) => ToolFit.Of(Rated((ToolRating.Sawing, sawing), (ToolRating.Precision, precision)), needs, Rules, quality);
        Assert.Equal(new ToolFit(true, 0, null), Of(3, 2));
        Assert.Equal(new ToolFit(true, -10, ToolRating.Precision), Of(3, 1));
        Assert.Equal(new ToolFit(true, 0, ToolRating.Precision), Of(4, 1));
        Assert.Equal(20, Of(5, 5).Bonus);
        Assert.Equal((30, -10), (Of(5, 5, 2).Bonus, Of(3, 2, -2).Bonus));
    }

    [Fact]
    public void MoreThanTwoPointsUnderItCannotDoIt()
    {
        ToolFit Of(int has, int needs) => ToolFit.Of(Rated((ToolRating.Heating, has)), Rated((ToolRating.Heating, needs)), Rules);
        Assert.True(Of(3, 5).Able);
        Assert.False(Of(2, 5).Able);
        Assert.False(Of(0, 1).Able); // and never something it isn't made for at all
        Assert.Equal(ToolRating.Heating, Of(2, 5).Lacks);
    }

    [Fact]
    public void ABetterToolIsFaster()
    {
        Assert.Equal(10f, new ToolFit(true, 0, null).Seconds(10f, Rules));
        Assert.Equal((6f, 14f), (new ToolFit(true, 20, null).Seconds(10f, Rules), new ToolFit(true, -20, null).Seconds(10f, Rules)));
        Assert.Equal(5f, new ToolFit(true, 90, null).Seconds(10f, Rules));
    }

    [Theory]
    [InlineData("Screwdriver", "BoardScrew")]
    [InlineData("SolderingIron", "BoardSolder")]
    [InlineData("WireCutters", "BoardCut")]
    [InlineData("Crowbar", "BoardPry")]
    [InlineData("KnifeItem", "BoardCut")]
    [InlineData("Scalpel", "BoardCut")]
    [InlineData("Screwdriver", "BoardPry")]
    public void TheseDoTheJob(string item, string step) => Assert.True(Fit(item, step).Able);

    [Theory]
    [InlineData("WireCutters", "BoardScrew")]
    [InlineData("WeldingTorch", "BoardSolder")]
    [InlineData("SwordItem", "BoardCut")]
    [InlineData("KnifeItem", "BoardPry")]
    [InlineData("SolderingIron", "BoardCut")]
    [InlineData("Crowbar", "BoardScrew")]
    public void TheseDoNot(string item, string step) => Assert.False(Fit(item, step).Able);
}
