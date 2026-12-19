using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the pose graph weapon scenario once for all its tests.</summary>
public sealed class PoseGraphWeaponRun
{
    public readonly ScenarioRun Run = new("pose-graph-weapon", ScenarioRun.Timeout(6));
}

