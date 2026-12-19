using System.Diagnostics;
using Xunit;
using var process = new Process { StartInfo = info };

namespace Asswipe.IntegrationTests;

/// <summary>Runs the death scenario once for all the death tests.</summary>
public sealed class DeathRun
{
    public readonly ScenarioRun Run = new("death", ScenarioRun.Timeout(12));
}

