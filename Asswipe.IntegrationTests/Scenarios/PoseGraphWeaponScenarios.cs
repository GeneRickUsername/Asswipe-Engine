using System.Collections;
using Arch.Core;
using Arch.Core.Extensions;
using System.Numerics;
using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// The Combat Pose Graph editor with the Sword: the posing characters hold the sword (drawn at the hand's grip socket) and
/// the stage faces a dummy opponent. Fists, which have no model, show no weapon. Every check prints a RESULT line.
/// </summary>
[Scenario("pose-graph-weapon")]
public static class PoseGraphWeaponScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var screens = Sys<UiScreenSystem>();
        bool shown = screens.Show(PoseGraphEditorSystem.ScreenId);
        Report.Check("editor", shown);
        if (!shown) yield break;
        for (int i = 0; i < 30; i++) yield return null;

        var ed = Sys<PoseGraphEditorSystem>();
        Report.Check("sword.loaded", ed.LoadWeapon("Sword") && ed.WeaponId == "Sword" && ed.StageActor != Entity.Null);
        for (int i = 0; i < 30; i++) yield return null;

        var stage = ed.StageActor;
        var guard = ed.Graph.Node("Guard_1SwordN")!;
        var actor = ed.Actors[guard.Index];
        var baked = Sys<AnimationEvaluationSystem>().GetBakedPoses(actor)!;
        var pose = baked.Get(guard.Move!.Pose)!;
        var map = SkeletonHierarchy.BoneMap(actor);
        int checkedBones = 0;
        float worst = 0f;
        for (int i = 0; i < pose.Bones.Length; i++)
        {
            string bone = baked.Skeleton.Names[i];
            if (pose.Mask[i] < 1f || !RigPoseMath.IsUpperBodyAndHips(bone)) continue;
            var rotation = map[bone].Get<TransformComponent>().Rotation;
            float dot = Quaternion.Dot(Quaternion.Normalize(rotation), Quaternion.Normalize(pose.Bones[i].Rotation));
            worst = MathF.Max(worst, 1f - MathF.Abs(dot));
            checkedBones++;
        }
        Report.Check("guard.matches", checkedBones > 0 && pose.SolvedEffectors > 0 && worst < 1e-6f,
            $"{checkedBones} authored bones, worst rotation error {worst}");
        var drawn = Sys<WeaponPlacementSystem>().Placed(stage);
        Report.Check("sword.in-hand", drawn.Any(p => p.Weapon == "Sword" && p.Where == WeaponPlacementSystem.Where.InHand),
            string.Join(", ", drawn.Select(p => $"{p.Weapon}:{p.Where}")));
        Report.Check("sword.entity", ed.WeaponParts(stage).Count > 0 && ed.WeaponParts(stage).All(e => e.IsAlive()));
        Report.Check("sword.on-nodes", ed.Actors.Count > 0 && ed.Actors.All(a => Sys<WeaponPlacementSystem>().Placed(a).Any(p => p.Where == WeaponPlacementSystem.Where.InHand)));

        var dummy = ed.DummyActor;
        Report.Check("dummy.exists", dummy != Entity.Null && dummy.IsAlive());
        if (dummy != Entity.Null && dummy.IsAlive())
        {
            double d = (dummy.Get<TransformComponent>().Position - stage.Get<TransformComponent>().Position).Length;
            Report.Check("dummy.in-front", d > 0.7 && d < 1.8, $"{d:0.00} m from the stage");
            Report.Check("dummy.unarmed", !Sys<WeaponPlacementSystem>().Placed(dummy).Any(p => p.Where == WeaponPlacementSystem.Where.InHand), string.Join(", ", Sys<WeaponPlacementSystem>().Placed(dummy).Select(p => $"{p.Weapon}:{p.Where}")));
        }

        Report.Check("fists.loaded", ed.LoadWeapon("Fists"));
        for (int i = 0; i < 30; i++) yield return null;
        Report.Check("fists.no-weapon", !Sys<WeaponPlacementSystem>().Placed(ed.StageActor).Any(p => p.Where == WeaponPlacementSystem.Where.InHand), string.Join(", ", Sys<WeaponPlacementSystem>().Placed(ed.StageActor).Select(p => $"{p.Weapon}:{p.Where}")));
        Report.Check("fists.dummy", ed.DummyActor != Entity.Null && ed.DummyActor.IsAlive());
    }
}
