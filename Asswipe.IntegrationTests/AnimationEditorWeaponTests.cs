using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the animation editor weapon scenario once for all its tests.</summary>
public sealed class AnimationEditorWeaponRun
{
    public readonly ScenarioRun Run = new("animation-editor-weapon", ScenarioRun.Timeout(6));
}

/// <summary>The Animation Editor's weapon button shows a weapon in the preview's hand; its prototype and bone buttons are drop-downs.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class AnimationEditorWeaponTests : IClassFixture<AnimationEditorWeaponRun>
{
    private readonly ScenarioRun _run;
    public AnimationEditorWeaponTests(AnimationEditorWeaponRun fixture) => _run = fixture.Run;

    [Fact] public void EditorOpensWithWeaponList() { _run.Assert("editor"); _run.Assert("weapons.listed"); _run.Assert("weapons.none-at-start"); }

    [Fact] public void SwordShowsInTheHand() { _run.Assert("weapon.dropdown-open"); _run.Assert("sword.in-hand"); _run.Assert("sword.entity"); }

    [Fact] public void WeaponStaysAcrossPrototypesAndClears() { _run.Assert("sword.kept-on-reload"); _run.Assert("weapon.none"); }

    [Fact] public void PrototypeAndBoneButtonsAreDropdowns() { _run.Assert("proto.dropdown-open"); _run.Assert("bone.dropdown-open"); _run.Assert("bone.dropdown-closed"); }
}
