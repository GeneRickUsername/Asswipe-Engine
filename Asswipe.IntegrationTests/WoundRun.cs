using System.Diagnostics;
using Xunit;
using var process = new Process { StartInfo = info };

namespace Asswipe.IntegrationTests;

/// <summary>Runs the wounds scenario once for all the wound tests.</summary>
public sealed class WoundRun
{
    public readonly ScenarioRun Run = new("wounds", TimeSpan.FromMinutes(12));
}

