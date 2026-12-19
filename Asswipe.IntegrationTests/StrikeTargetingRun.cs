using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Combat;
using System.Numerics;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the strike targeting scenario once for all the strike targeting tests.</summary>
public sealed class StrikeTargetingRun
{
    public readonly ScenarioRun Run = new("strike-targeting", ScenarioRun.Timeout(8));
}

