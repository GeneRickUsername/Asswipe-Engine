namespace Asswipe.IntegrationTests;

/// <summary>Runs the machine standing scenario once for its tests.</summary>
public sealed class MachineStandRun
{
    public readonly ScenarioRun Run = new("machine-stand", ScenarioRun.Timeout(6));
}
