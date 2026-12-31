using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Every scenario can be launched by its name.</summary>
public sealed class ScenarioRegistryTests
{
    [Fact]
    public void EveryScenarioClassIsMarked()
    {
        var registered = ScenarioRegistry.All().Select(s => s.Type).ToHashSet();
        Assert.NotEmpty(registered);
        var forgotten = typeof(ScenarioRegistry).Assembly.GetTypes()
            .Where(t => t.Name.EndsWith("Scenarios", StringComparison.Ordinal) && ScenarioRegistry.RunMethod(t) != null && !registered.Contains(t))
            .Select(t => t.Name);
        Assert.Empty(forgotten); // add [Scenario("name")] to the class
    }

    [Fact]
    public void EveryMarkedClassCanRun() =>
        Assert.Empty(ScenarioRegistry.All().Where(s => ScenarioRegistry.RunMethod(s.Type) == null).Select(s => s.Name));

    [Fact]
    public void NoTwoScenariosShareAName() =>
        Assert.Empty(ScenarioRegistry.All().GroupBy(s => s.Name).Where(g => g.Count() > 1).Select(g => g.Key));
}
