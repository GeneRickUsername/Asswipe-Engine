using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class SettlementEntryRun
{
    public readonly ScenarioRun Run = new("settlement-entry", ScenarioRun.Timeout(6));
}

/// <summary>Every house of the town in Solar.yml can be walked into from its street, and every staircase walked up.</summary>
[Trait("Category", "Integration")]
public sealed class SettlementEntryTests : IClassFixture<SettlementEntryRun>
{
    private readonly ScenarioRun _run;
    public SettlementEntryTests(SettlementEntryRun fixture) => _run = fixture.Run;

    [Fact] public void EveryHouseIsEnteredOnFoot() => AssertAll("enter.");

    [Fact] public void EveryStaircaseIsWalkedUp() => AssertAll("stairs.");

    private void AssertAll(string prefix)
    {
        _run.Assert("town");
        string[] ids = [.. _run.Results.Keys.Where(id => id.StartsWith(prefix, StringComparison.Ordinal))];
        Assert.NotEmpty(ids);
        Assert.All(ids, _run.Assert);
        Assert.Equal(0, _run.ExitCode);
    }
}

public sealed class ArchitectureRun
{
    public readonly ScenarioRun Run = new("architecture", ScenarioRun.Timeout(6));
}

/// <summary>Every building that only stands where it is put finds room on a lot and can be walked into: its doors, wings, stairs, balconies and outside steps.</summary>
[Trait("Category", "Integration")]
public sealed class ArchitectureTests(ArchitectureRun fixture) : IClassFixture<ArchitectureRun>
{
    [Theory, InlineData("ClockTower"), InlineData("StorybookInn"), InlineData("TownChurch"), InlineData("TownHall"), InlineData("CastleKeep")]
    public void EveryPartOfItIsReachedOnFoot(string id)
    {
        fixture.Run.Assert($"{id}.stands");
        string[] ids = [.. fixture.Run.Results.Keys.Where(k => k.StartsWith(id + ".", StringComparison.Ordinal))];
        Assert.Contains(ids, k => k.StartsWith($"{id}.door", StringComparison.Ordinal));
        Assert.Contains(ids, k => k.StartsWith($"{id}.wing", StringComparison.Ordinal));
        Assert.All(ids, fixture.Run.Assert);
    }

    [Fact] public void TheInnIsEnteredUpItsOutsideSteps() => fixture.Run.Assert("StorybookInn.steps");
}
