using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the pose graph weapon scenario once for all its tests.</summary>
public sealed class PoseGraphWeaponRun
{
    public readonly ScenarioRun Run = new("pose-graph-weapon", ScenarioRun.Timeout(6));
}

/// <summary>The Combat Pose Graph editor shows the weapon in the posed characters' hands and stages a dummy opponent.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class PoseGraphWeaponTests : IClassFixture<PoseGraphWeaponRun>
{
    private readonly ScenarioRun _run;
    public PoseGraphWeaponTests(PoseGraphWeaponRun fixture) => _run = fixture.Run;

    [Fact] public void EditorOpensWithTheSword() { _run.Assert("editor"); _run.Assert("sword.loaded"); }

    [Fact] public void SwordIsInTheStageHand() { _run.Assert("sword.in-hand"); _run.Assert("sword.entity"); }

    [Fact] public void EveryPoseHoldsTheSword() => _run.Assert("sword.on-nodes");

    [Fact] public void DummyStandsInFrontOfTheStage() { _run.Assert("dummy.exists"); _run.Assert("dummy.in-front"); _run.Assert("dummy.unarmed"); }

    [Fact] public void FistsShowNoWeapon() { _run.Assert("fists.loaded"); _run.Assert("fists.no-weapon"); _run.Assert("fists.dummy"); }
}
