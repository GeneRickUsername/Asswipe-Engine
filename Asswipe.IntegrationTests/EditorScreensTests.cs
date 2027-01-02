using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What every editor has to do: fit a 1280 x 720 window, leave room for what is edited, undo, and ask before changes are lost.</summary>
[Trait("Category", "Integration")]
public sealed class EditorScreensTests : IClassFixture<EditorScreensRun>
{
    public static readonly TheoryData<string> Editors =
    [
        "AnimationEditor",
        "ColliderEditor",
        "CreatureEditor",
        "PlantEditor",
        "HullEditor",
        "CreatureParts",
        "ArmorEditor",
        "InventoryEditor",
        "ConstraintsEditor",
        "WeaponEditor",
        "ProceduralEditor",
        "HandPoseEditor",
        "ArmorWorkshop",
        "ArmsWorkshop",
        "ClothingWorkshop",
    ];

    private readonly ScenarioRun _run;
    public EditorScreensTests(EditorScreensRun fixture) => _run = fixture.Run;

    [Theory, MemberData(nameof(Editors))] public void EveryButtonIsOnTheScreen(string editor) { _run.Assert($"{editor}.fits"); _run.Assert($"{editor}.help"); }

    [Theory, MemberData(nameof(Editors))] public void ThePanelsLeaveRoom(string editor) => _run.Assert($"{editor}.free");

    [Theory, MemberData(nameof(Editors))] public void AnEditIsUndoneAndNotLost(string editor) => _run.Assert($"{editor}.undo");

    [Theory, MemberData(nameof(Editors))] public void LoadingAnotherFileAsksFirst(string editor)
    {
        // These two have nothing else to load: one keeps all its poses, the other has one outfit.
        if (editor is not ("HandPoseEditor" or "ArmorWorkshop")) _run.Assert($"{editor}.switch");
    }

    [Fact] public void TunedMotionIsSavedToTheCharacter() { _run.Assert("motion.saved"); _run.Assert("motion.rest"); }
}
