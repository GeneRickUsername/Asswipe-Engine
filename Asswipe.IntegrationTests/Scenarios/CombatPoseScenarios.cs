using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.IK;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// The player's fists in the Arena: a jab and a heavy cross thrown at a foe standing in front, checking what the posed
/// body does with them. The striking hand closes into the fist the attack poses bake in (Hand_Fist), and the move's own
/// turn of the head and chest stays on top of the head look instead of being turned straight back to the foe. Every check
/// prints a RESULT line (see <see cref="CombatPoseTests"/>).
/// </summary>
public static class CombatPoseScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();

    static Dictionary<string, Entity> Bones(Entity e)
    {
        var map = new Dictionary<string, Entity>(StringComparer.Ordinal);
        SkeletonHierarchy.BuildBoneNameMap(e, map);
        return map;
    }

    static void Place(Entity e, Vector3 at, float yaw)
    {
        ref var t = ref e.Get<TransformComponent>();
        t.Position = new Vector3D<double>(at.X, at.Y, at.Z);
        t.Rotation = CombatMovementSystem.Orientation(Vector3.UnitY, yaw);
        ref var m = ref e.Get<CombatMovementComponent>();
        m.Velocity = Vector3.Zero; m.Yaw = yaw; m.Maneuver = Maneuver.None;
        if (e.Has<AimComponent>()) e.Get<AimComponent>().Yaw = yaw;
        if (!e.Has<TransformDirtyComponent>()) e.Add(new TransformDirtyComponent());
    }

    /// <summary>Angle between two rotations (degrees).</summary>
    static float Angle(Quaternion a, Quaternion b)
    {
        float d = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        return 2f * MathF.Acos(Math.Clamp(d, 0f, 1f)) * 180f / MathF.PI;
    }

    /// <summary>The head's world rotation relative to the body's.</summary>
    static Quaternion HeadInBody(Entity rig, Entity head)
    {
        Matrix4x4.Decompose(SkeletonHierarchy.ComputeWorldMatrix(head).ToFloat(), out _, out Quaternion world, out _);
        return Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(world), Quaternion.Inverse(rig.Get<TransformComponent>().Rotation)));
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        var p = Player;
        Entity foe = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null || p == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        Sys<WoundCareSystem>().Enabled = false;

        var attacks = Sys<AttackAnimationSystem>();
        var loco = Sys<ProceduralLocomotionSystem>();
        var stepper = Sys<TurnStepAnimationSystem>();
        var rest = Sys<AnimationEvaluationSystem>().GetRestPose(p);
        var fist = Sys<PoseCache>().Get("Hand_Fist");
        var bones = Bones(p);
        Report.Check("rig", rest != null && fist != null && bones.ContainsKey("head") && bones.ContainsKey("f_index.02.L") && bones.ContainsKey("f_index.02.R"),
            $"rest {rest != null}, Hand_Fist {fist != null}, head {bones.ContainsKey("head")}, fingers {bones.ContainsKey("f_index.02.L")}");
        if (rest == null || fist == null || !bones.ContainsKey("head")) yield break;
        Entity head = bones["head"];

        // The player faces +X with the foe 1.6 m in front (in look range, out of reach of a jab), facing back.
        var spot = Pos(p);
        float yaw = MathF.PI / 2f;
        var ahead = Vector3.Transform(Vector3.UnitZ, CombatMovementSystem.Orientation(Vector3.UnitY, yaw));
        var foeSpot = spot + ahead * 1.6f;
        void HoldFoe()
        {
            Place(foe, foeSpot, yaw + MathF.PI);
            foe.Get<CombatActionComponent>().Intent = default;
        }
        for (float t = 0; t < 2.5f; t += ScenarioApp.LastDelta) { Place(p, spot, yaw); HoldFoe(); yield return null; }
        Report.Info($"look target {(p.Get<CombatMovementComponent>().HasLookTarget ? "on the foe" : "none")}");

        // How far each finger bone of a hand is from the fist it should make (worst bone, degrees), and from the rest pose.
        string[] fingers = { "f_index.02", "f_middle.02", "f_ring.02", "f_pinky.02", "f_index.01", "f_middle.01" };
        (float OffFist, float OffRest) Hand(string side)
        {
            float offFist = 0f, offRest = 0f;
            foreach (var f in fingers)
            {
                string name = f + "." + side;
                if (!bones.TryGetValue(name, out var bone) || !fist.TryFind(name, out int k) || !rest.TryGetValue(name, out var r)) continue;
                var now = bone.Get<TransformComponent>().Rotation;
                offFist = MathF.Max(offFist, Angle(now, fist.Samples[k].Rotation));
                offRest = MathF.Max(offRest, Angle(now, r.Rotation));
            }
            return (offFist, offRest);
        }
        float fistFromRest = 0f;
        foreach (var f in fingers)
            if (fist.TryFind(f + ".L", out int k) && rest.TryGetValue(f + ".L", out var r)) fistFromRest = MathF.Max(fistFromRest, Angle(fist.Samples[k].Rotation, r.Rotation));

        Quaternion guardHead = HeadInBody(p, head);

        // One move thrown at the foe: track the striking hand, the move's head offset and the head against the guard.
        IEnumerator Throw(string name, bool heavy, string side)
        {
            ref var a = ref p.Get<CombatActionComponent>();
            if (heavy) a.Intent.Heavy = true; else a.Intent.Attack = true;
            int steps0 = stepper.Steps.GetValueOrDefault(p);
            float maxHipsShift = 0f, maxHipsTurn = 0f, maxCarry = 0f;
            float maxOffset = 0f, maxUsed = 0f, maxHeadTurn = 0f, worstFist = 0f, bestRest = 0f;
            bool struck = false;
            float t = 0f;
            for (; t < 3f; t += ScenarioApp.LastDelta)
            {
                HoldFoe();
                yield return null;
                var state = p.Get<CombatActionComponent>().State;
                float off = attacks.HeadOffsetDegrees(p);
                maxOffset = MathF.Max(maxOffset, off);
                maxUsed = MathF.Max(maxUsed, loco.LastMoveOffset(p));
                var (hs, ht) = attacks.HipsOffsetSize(p);
                maxHipsShift = MathF.Max(maxHipsShift, hs); maxHipsTurn = MathF.Max(maxHipsTurn, ht);
                maxCarry = MathF.Max(maxCarry, stepper.LastHipsCarry.GetValueOrDefault(p));
                maxHeadTurn = MathF.Max(maxHeadTurn, Angle(HeadInBody(p, head), guardHead));
                if (state == CombatActionState.Active || (state == CombatActionState.Recovery && !struck))
                {
                    // Measured once the strike is out: the end of the active window or the start of the recovery.
                    var (offFist, offRest) = Hand(side);
                    if (state == CombatActionState.Recovery || p.Get<CombatActionComponent>().StateTime > p.Get<CombatActionComponent>().StateLength * 0.6f)
                    {
                        worstFist = MathF.Max(worstFist, offFist);
                        bestRest = MathF.Max(bestRest, offRest);
                        struck = true;
                    }
                }
                if (struck && state == CombatActionState.Idle) break;
            }
            Report.Info($"{name}: struck {struck}, fist off {worstFist:0.0} deg (rest {bestRest:0.0}, fist vs rest {fistFromRest:0.0}), head offset max {maxOffset:0.0} deg (look used {maxUsed:0.0}), head turned {maxHeadTurn:0.0} deg from the guard, {t:0.00} s");
            Report.Check($"{name}.fist", struck && worstFist < 20f && bestRest > fistFromRest * 0.5f,
                $"fingers {worstFist:0.0} deg off the fist, {bestRest:0.0} deg off rest (fist is {fistFromRest:0.0} deg off rest)");
            Report.Check($"{name}.head-offset", maxOffset > 2f && maxUsed > 2f, $"move turned the head {maxOffset:0.0} deg, head look kept {maxUsed:0.0} deg");
            Report.Check($"{name}.head-follows-move", maxHeadTurn > MathF.Min(maxOffset * 0.4f, 6f), $"head turned {maxHeadTurn:0.0} deg from the guard (move offset {maxOffset:0.0})");
            int steps = stepper.Steps.GetValueOrDefault(p) - steps0;
            Report.Info($"{name}: hips moved {maxHipsShift:0.000} m / {maxHipsTurn:0.0} deg, feet carried {maxCarry:0.000} m, {steps} steps (step at {stepper.StepDistance:0.00} m)");
            Report.Check($"{name}.hips-carry", (maxHipsShift < 0.002f && maxHipsTurn < 1f) || maxCarry > 0.002f,
                $"hips moved {maxHipsShift:0.000} m / {maxHipsTurn:0.0} deg, feet carried {maxCarry:0.000} m");
            Report.Check($"{name}.shuffle", maxCarry < stepper.StepDistance * 1.2f || steps > 0, $"feet carried {maxCarry:0.000} m, {steps} steps");
            // Settle back into the guard: the offset lets go.
            for (float s = 0; s < 1.2f; s += ScenarioApp.LastDelta) { Place(p, spot, yaw); HoldFoe(); yield return null; }
            Report.Check($"{name}.offset-clears", attacks.HeadOffsetDegrees(p) == 0f && loco.LastMoveOffset(p) == 0f && attacks.HipsOffsetSize(p) == (0f, 0f),
                $"{attacks.HeadOffsetDegrees(p):0.0} deg left after the move ({p.Get<CombatActionComponent>().State})");
        }

        var jab = Throw("jab", false, "L"); while (jab.MoveNext()) yield return null;
        guardHead = HeadInBody(p, head);
        var cross = Throw("cross", true, "R"); while (cross.MoveNext()) yield return null;
    }
}
