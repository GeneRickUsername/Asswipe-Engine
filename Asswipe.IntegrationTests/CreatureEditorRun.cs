namespace Asswipe.IntegrationTests;

/// <summary>Runs the creature editor scenario once for all its tests.</summary>
public sealed class CreatureEditorRun
{
    public readonly ScenarioRun Run = new("creature-editor", ScenarioRun.Timeout(6));
}
