using System.Diagnostics;
using Xunit;
using var process = new Process { StartInfo = info };

namespace Asswipe.IntegrationTests;

/// <summary>Runs the pain scenario once for all the pain tests.</summary>
public sealed class PainRun
{
    public readonly ScenarioRun Run = new("pain", ScenarioRun.Timeout(12));
}

