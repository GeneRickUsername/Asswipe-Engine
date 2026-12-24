namespace Asswipe.IntegrationTests;

/// <summary>Runs the body part editor scenario once for all its tests.</summary>
public sealed class CreaturePartsRun
{
    public readonly ScenarioRun Run = new("creature-parts", ScenarioRun.Timeout(6));
}
