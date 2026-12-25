using System.Collections;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// The Weapon Editor draws each weapon from its saved .obj model (not box parts) and uses the shared drop-downs for the
/// weapon, preview skeleton and model. Every check prints a RESULT line.
/// </summary>
[Scenario("weapon-editor-model")]
public static class WeaponEditorModelScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static bool Drawn(WeaponEditorSystem ed) => ed.ModelEntity.IsAlive() && ed.ModelEntity.Has<RenderMeshComponent>();

    static bool Ready(WeaponEditorSystem ed) => ed.RigReady && ed.ModelPath == ed.Working.Model && Drawn(ed);

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        bool shown = Sys<UiScreenSystem>().Show(WeaponEditorSystem.ScreenId);
        Report.Check("editor", shown);
        if (!shown) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        var ed = Sys<WeaponEditorSystem>();
        var proto = Sys<PrototypeManager>();

        // Every weapon definition names a model that exists on disk, and the model list offers them.
        var missing = proto.EnumeratePrototypes<WeaponDefinitionPrototype>()
            .Where(d => !File.Exists(d.Skeleton.Length > 0 ? d.Skeleton : d.Model)).Select(d => d.ID).ToList();
        Report.Check("weapons.all-have-models", missing.Count == 0, string.Join(",", missing));
        Report.Check("models.listed", ed.ModelFiles.Count > 1 && ed.ModelFiles[0] == WeaponEditorSystem.NoModel && ed.ModelFiles.Contains("Assets/Models/sword.obj"), string.Join(",", ed.ModelFiles));

        // The weapon drop-down opens (alone), and picking loads that weapon drawn from its model.
        ed.Handle("wpn:weapon-dropdown");
        Report.Check("weapon.dropdown-open", ed.WeaponDropdownOpen && !ed.SkeletonDropdownOpen);
        ed.Handle("wpn:skel-dropdown");
        Report.Check("skeleton.dropdown-open", ed.SkeletonDropdownOpen && !ed.WeaponDropdownOpen);
        ed.Handle("wpn:model-dropdown");
        Report.Check("model.dropdown-open", ed.ModelDropdownOpen && !ed.SkeletonDropdownOpen);
        ed.Handle("wpn:model-dropdown");
        Report.Check("model.dropdown-closed", !ed.ModelDropdownOpen);

        ed.LoadWeapon("Sword");
        for (int i = 0; i < 600 && !Ready(ed); i++) yield return null;
        Report.Check("sword.model", ed.Working.Model == "Assets/Models/sword.obj" && Ready(ed));

        ed.LoadWeapon("Pistol");
        for (int i = 0; i < 600 && !Ready(ed); i++) yield return null;
        Report.Check("pistol.model", ed.Working.Model == "Assets/Models/pistol.obj" && Ready(ed));

        // Picking another model swaps the drawn mesh; "(none: boxes)" falls back to the parts.
        ed.SetModel("Assets/Models/hammer.obj");
        for (int i = 0; i < 600 && !Ready(ed); i++) yield return null;
        Report.Check("model.swapped", ed.Working.Model == "Assets/Models/hammer.obj" && Ready(ed));
        ed.SetModel(WeaponEditorSystem.NoModel);
        for (int i = 0; i < 10; i++) yield return null;
        Report.Check("model.none", ed.Working.Model.Length == 0 && !ed.ModelEntity.IsAlive());
    }
}
