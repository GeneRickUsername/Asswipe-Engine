namespace Asswipe.IntegrationTests;

/// <summary>Opens every editor once for all the tests of them.</summary>
public sealed class EditorScreensRun
{
    public readonly ScenarioRun Run = new("editor-screens", ScenarioRun.Timeout(6));
}
