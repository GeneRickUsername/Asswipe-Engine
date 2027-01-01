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
