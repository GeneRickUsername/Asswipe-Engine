using System.Collections;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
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

        foreach (string id in new[] { "M1911", "AR15", "ColtPython", "Bow" })
        {
            ed.LoadWeapon(id);
            for (int i = 0; i < 600 && !(ed.RigReady && ed.ModelPath == ed.Working.Skeleton && Drawn(ed) && ed.ModelEntity.Has<SkeletonComponent>()); i++) yield return null;
            for (int i = 0; i < 90; i++) yield return null;
            float off = Off(ed, WeaponSocketKind.Grip, ed.Working.HandBone);
            // The body stands square to a bow here, so its wrist can't quite follow; in game the bow is in the hand.
            float slack = ed.Working.Bow != null ? 0.07f : 0.02f;
            Report.Check($"skeletal.{id}.grip", off < slack, $"palm {off * 1000f:0} mm from the grip");
            if (ed.Working.Mechanism is { } m)
            {
                double finger = Between(ed, "f_index.03.R", WeaponSocketKind.Trigger);
                Report.Check($"skeletal.{id}.finger", finger < 0.05, $"the last bone of the index finger {finger * 1000:0} mm from the trigger");
                int part = m.IndexOf(m.Handle.Length > 0 ? m.Handle : m.Hammer);
                var before = Bone(ed, m.Parts[part].Bone);
                ed.Bench.Take(part, m.Parts[part].Travel);
                for (int i = 0; i < 30; i++) yield return null;
                var after = Bone(ed, m.Parts[part].Bone);
                Report.Check($"skeletal.{id}.drag", ed.Sim.Firearm.Mechanism!.X[part] > m.Parts[part].Travel * 0.9f && before != after, $"{before} to {after}");
                ed.Bench.Release();
                for (int i = 0; i < 60; i++) yield return null;
                ed.Handle("wpn:pull");
                for (int i = 0; i < 60; i++) yield return null;
                Report.Check($"skeletal.{id}.fires", ed.Sim.Log.Contains("bang"), string.Join(", ", ed.Sim.Log));
            }
            else
            {
                ed.Bench.Take(-1, 0.4f);
                for (int i = 0; i < 90; i++) yield return null;
                float held = Off(ed, WeaponSocketKind.Grip, ed.Working.HandBone);
                float hand = Off(ed, WeaponSocketKind.Nock, ed.Working.SupportBone);
                Report.Check($"skeletal.{id}.drag", hand < 0.03f && held < slack && ed.Sim.String.Pull > 0.39f, $"palm {held * 1000f:0} mm from the grip, fingers {hand * 1000f:0} mm from the drawn string");
                ed.Bench.Release();
                for (int i = 0; i < 120; i++) yield return null;
                Report.Check($"skeletal.{id}.fires", ed.Sim.ArrowsLoosed == 1 && MathF.Abs(ed.Sim.String.Pull) < 0.02f, $"string {ed.Sim.String.Pull:0.000}");
            }
        }
    }

    /// <summary>How far the hand's own socket is from the weapon's.</summary>
    static float Off(WeaponEditorSystem ed, WeaponSocketKind kind, string hand)
    {
        int i = ed.Working.Sockets.FindIndex(s => s.Kind == kind);
        return ed.TryGetSocketWorld(i, out var at, out _) && HandSockets.TryWorld(ed.PreviewEntity, hand, ed.Working.Sockets[i].Hand, out var palm, out _) ? (float)(at - palm).Length : float.MaxValue;
    }

    static double Between(WeaponEditorSystem ed, string bone, WeaponSocketKind kind) =>
        ed.TryGetSocketWorld(ed.Working.Sockets.FindIndex(s => s.Kind == kind), out var at, out _) && SkeletonHierarchy.BoneMap(ed.PreviewEntity).TryGetValue(bone, out var b)
            ? (SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation() - at).Length : double.MaxValue;

    static string Bone(WeaponEditorSystem ed, string bone)
    {
        var t = SkeletonHierarchy.BoneMap(ed.ModelEntity)[bone].Get<TransformComponent>();
        return $"{t.Position.X:0.0000} {t.Position.Y:0.0000} {t.Position.Z:0.0000} {t.Rotation.X:0.000} {t.Rotation.W:0.000}";
    }
}
