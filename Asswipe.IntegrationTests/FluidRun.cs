using System.Diagnostics;
using Xunit;
using var process = new Process { StartInfo = info };

namespace Asswipe.IntegrationTests;

/// <summary>Runs the fluids scenario once for all the fluid tests.</summary>
public sealed class FluidRun
{
    public readonly ScenarioRun Run = new("fluids", ScenarioRun.Timeout(12));
}

