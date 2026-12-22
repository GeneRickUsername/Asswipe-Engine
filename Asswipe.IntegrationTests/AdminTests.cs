using Asswipe.Shared.Network;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class AdminTests
{
    [Fact]
    public void OnlyTheRightPasswordLogsInAndGuessingIsCutOff()
    {
        Assert.False(new AdminGate(null).TryLogin("a", ""));
        var gate = new AdminGate("cheese");

        Assert.True(gate.TryLogin("a", "cheese"));
        for (int i = 0; i < AdminGate.MaxFailures; i++) Assert.False(gate.TryLogin("b", "guess"));
        Assert.False(gate.TryLogin("b", "cheese"));
        Assert.True(gate.TryLogin("a", "cheese"));
    }
}
