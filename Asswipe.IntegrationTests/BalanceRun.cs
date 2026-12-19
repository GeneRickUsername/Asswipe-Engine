using System.Diagnostics;
using Xunit;
using var process = new Process { StartInfo = info };

namespace Asswipe.IntegrationTests;

/// <summary>Runs the balance scenario once for all the balance tests.</summary>
public sealed class BalanceRun
{
    public readonly ScenarioRun Run = new("balance", ScenarioRun.Timeout(25));
}

