using Xunit;

namespace Asswipe.IntegrationTests;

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

    /// <summary>The palm is on the grip, the finger at the trigger, a part goes with the mouse, and then the weapon works.</summary>
    [Theory]
    [InlineData("M1911")]
    [InlineData("AR15")]
    [InlineData("ColtPython")]
    [InlineData("Bow")]
    public void SkeletalWeaponsAreHeldAndWorked(string id)
    {
        _run.Assert($"skeletal.{id}.grip");
        if (id != "Bow") _run.Assert($"skeletal.{id}.finger");
        _run.Assert($"skeletal.{id}.drag");
        _run.Assert($"skeletal.{id}.fires");
    }
}

