using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the combat pose scenario once for all the combat pose tests.</summary>
public sealed class CombatPoseRun
{
    public readonly ScenarioRun Run = new("combat-pose", TimeSpan.FromMinutes(8));
}

