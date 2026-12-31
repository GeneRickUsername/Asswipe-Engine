using System.Collections;
using Arch.Core.Extensions;
using System.Numerics;
using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// The Animation Editor's weapon button and drop-downs: the weapon list, the sword shown in the preview's hand, and the
/// entity prototype and bone buttons opening lists that pick like the pose drop-down. Every check prints a RESULT line.
/// </summary>
[Scenario("animation-editor-weapon")]
public static class AnimationEditorWeaponScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

    public static IEnumerator Run()
    {
        yield return Frames(5);
        bool shown = Sys<UiScreenSystem>().Show(AnimationEditorSystem.ScreenId);
        Report.Check("editor", shown);
        if (!shown) yield break;
        yield return Frames(60);

        var ed = Sys<AnimationEditorSystem>();
        Report.Check("weapons.listed", ed.WeaponIds.Count > 1 && ed.WeaponIds[0] == AnimationEditorSystem.NoWeapon && ed.WeaponIds.Contains("Sword"), string.Join(",", ed.WeaponIds));
        Report.Check("weapons.none-at-start", ed.WeaponId.Length == 0 && ed.WeaponParts.Count == 0);

        // The weapon button's drop-down opens, lists, and picks the sword into the hand.
        ed.Handle("anim:weapon-dropdown");
        yield return Frames(3);
        Report.Check("weapon.dropdown-open", ed.WeaponDropdownOpen && !ed.PoseDropdownOpen);
        ed.SetWeapon("Sword");
        yield return Frames(30);
        var placed = Sys<WeaponPlacementSystem>().Placed(ed.PreviewEntity);
        Report.Check("sword.in-hand", placed.Any(p => p.Weapon == "Sword" && p.Where == WeaponPlacementSystem.Where.InHand), string.Join(", ", placed.Select(p => $"{p.Weapon}:{p.Where}")));
        Report.Check("sword.entity", ed.WeaponParts.Count > 0 && ed.WeaponParts.All(e => e.IsAlive()));

        // Compare the actual preview locals to the saved pose on this same skeleton.
        const string guard = "Atk_1Sword_Guard";
        ed.LoadPoseById(guard);
        yield return Frames(4);
        var set = Sys<AnimationEvaluationSystem>().GetBakedPoses(ed.PreviewEntity)!;
        var saved = set.Get(guard)!;
        var bones = SkeletonHierarchy.BoneMap(ed.PreviewEntity);
        string mismatch = "";
        float WorstRotationError()
        {
            float worst = 0;
            for (int i = 0; i < saved.Bones.Length; i++)
            {
                if (saved.Mask[i] < 1f) continue;
                var actual = bones[set.Skeleton.Names[i]].Get<TransformComponent>().Rotation;
                float dot = Quaternion.Dot(Quaternion.Normalize(actual), Quaternion.Normalize(saved.Bones[i].Rotation));
                float error = 1f - MathF.Abs(dot);
                if (error > worst)
                {
                    var preview = set.Get(AnimationEditorSystem.WorkingPoseId)!;
                    mismatch = $"{set.Skeleton.Names[i]} baked dot {Quaternion.Dot(preview.Bones[i].Rotation, saved.Bones[i].Rotation)}";
                }
                worst = MathF.Max(worst, error);
            }
            return worst;
        }
        float initial = WorstRotationError();
        int bakes = set.BakeCount;
        yield return Frames(4);
        Report.Check("preview.stable", bakes == set.BakeCount);
        ed.SelectEffector("hand.R");
        ed.MoveEffector(new Vector3(0.02f, 0f, 0f));
        yield return Frames(3);
        Report.Check("preview.edit", WorstRotationError() > 1e-6f && set.BakeCount > bakes);
        ed.LoadPoseById("Atk_CrossWindup");
        yield return Frames(3);
        ed.LoadPoseById(guard);
        yield return Frames(3);
        float restored = WorstRotationError();
        Report.Check("preview.matches", saved.SolvedEffectors > 0 && initial < 1e-6f && restored < 1e-6f,
            $"solved {saved.SolvedEffectors}, initial rotation error {initial}, after reload {restored}, {mismatch}");

        // Prototype and bone buttons open exactly one list at a time.
        ed.Handle("anim:proto-dropdown");
        Report.Check("proto.dropdown-open", ed.ProtoDropdownOpen && !ed.WeaponDropdownOpen);
        ed.Handle("anim:bone-dropdown");
        Report.Check("bone.dropdown-open", ed.BoneDropdownOpen && !ed.ProtoDropdownOpen);
        ed.Handle("anim:bone-dropdown");
        Report.Check("bone.dropdown-closed", !ed.BoneDropdownOpen);

        // The pick survives loading another prototype.
        var proto = Sys<Asswipe.Shared.YAML.PrototypeManager>();
        string other = proto.EntityPrototypeIds.First(id => id != AnimationEditorSystem.DefaultPrototype
            && proto.TryGetEntityPrototype(id)!.Components.ContainsKey("Ragdoll"));
        string before = ed.PreviewEntity.IsAlive() ? "ok" : "dead";
        ed.Handle("anim:proto-input", text: other);
        yield return Frames(60);
        Report.Check("sword.kept-on-reload", ed.WeaponId == "Sword" && before == "ok");

        ed.SetWeapon(AnimationEditorSystem.NoWeapon);
        yield return Frames(30);
        Report.Check("weapon.none", ed.WeaponId.Length == 0 && ed.WeaponParts.Count == 0);

    }
}
