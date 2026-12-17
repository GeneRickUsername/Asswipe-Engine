using Asswipe.IntegrationTests.Scenarios;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the weapon editor model scenario once for all its tests.</summary>
public sealed class WeaponEditorModelRun
{
    public readonly ScenarioRun Run = new("weapon-editor-model", ScenarioRun.Timeout(6));
}

/// <summary>The Weapon Editor draws weapons from their saved .obj models and uses the shared drop-downs.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class WeaponEditorModelTests : IClassFixture<WeaponEditorModelRun>
{
    private readonly ScenarioRun _run;
    public WeaponEditorModelTests(WeaponEditorModelRun fixture) => _run = fixture.Run;

    [Fact] public void EveryWeaponHasASavedModel() { _run.Assert("editor"); _run.Assert("weapons.all-have-models"); _run.Assert("models.listed"); }

    [Fact] public void DropdownsOpenOneAtATime() { _run.Assert("weapon.dropdown-open"); _run.Assert("skeleton.dropdown-open"); _run.Assert("model.dropdown-open"); _run.Assert("model.dropdown-closed"); }

    [Fact] public void WeaponsDrawFromTheirModels() { _run.Assert("sword.model"); _run.Assert("pistol.model"); _run.Assert("model.swapped"); _run.Assert("model.none"); }
}
