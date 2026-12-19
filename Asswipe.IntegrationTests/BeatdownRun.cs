using System.Diagnostics;
using Xunit;
using var process = new Process { StartInfo = info };

namespace Asswipe.IntegrationTests;

/// <summary>Runs the beatdown scenario once for all the beatdown tests.</summary>
public sealed class BeatdownRun
{
    public readonly ScenarioRun Run = new("beatdown", ScenarioRun.Timeout(12));
}

