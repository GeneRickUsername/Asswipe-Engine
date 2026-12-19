using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the weapon editor model scenario once for all its tests.</summary>
public sealed class WeaponEditorModelRun
{
    public readonly ScenarioRun Run = new("weapon-editor-model", ScenarioRun.Timeout(6));
}

