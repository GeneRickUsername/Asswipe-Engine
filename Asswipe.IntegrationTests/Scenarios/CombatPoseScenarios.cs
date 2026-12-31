using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.IK;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Movement;
using Silk.NET.Maths;
using Asswipe.Shared.Components.IK;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// The player's fists in the Arena: a jab and then a cross thrown at a foe standing in front, checking what the posed
/// body does with them. The striking hand closes into the fist the attack poses bake in (Hand_Fist), and the move's own
/// turn of the head and chest stays on top of the head look instead of being turned straight back to the foe. Every check
/// prints a RESULT line (see <see cref="CombatPoseTests"/>).
/// </summary>
[Scenario("combat-pose")]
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
        bool playing = sp.PlayOnGround("Arena");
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
        var rest = Sys<AnimationEvaluationSystem>().GetRestPose(p);
        var fist = Sys<PoseCache>().Get("Hand_Fist");
        var bones = Bones(p);
        Report.Check("rig", rest != null && fist != null && bones.ContainsKey("head") && bones.ContainsKey("f_index.02.L") && bones.ContainsKey("f_index.02.R"),
            $"rest {rest != null}, Hand_Fist {fist != null}, head {bones.ContainsKey("head")}, fingers {bones.ContainsKey("f_index.02.L")}");
        if (rest == null || fist == null || !bones.ContainsKey("head")) yield break;
        bool wallCfg = p.Has<WallRunPoseConfigComponent>() && p.Has<WallRunPoseStateComponent>();
        var wc = wallCfg ? p.Get<WallRunPoseConfigComponent>() : default;
        Report.Check("wallrun.config", wallCfg && wc.SidePush > 0f && wc.Stride > 0f && wc.FootDrop > 0f,
            $"components {wallCfg}, side push {wc.SidePush}, stride {wc.Stride}, foot drop {wc.FootDrop}");
        bool defCfg = p.Has<DefensePoseConfigComponent>();
        var dc = defCfg ? p.Get<DefensePoseConfigComponent>() : default;
        Report.Check("defense.config", defCfg && dc.ForearmHandRise > 0f && dc.ShinFootDrop > 0f && dc.HandLeftBone == "hand.L",
            $"component {defCfg}, hand rise {dc.ForearmHandRise}, shin drop {dc.ShinFootDrop}");
        bool groundCfg = p.Has<RigGroundingConfigComponent>();
        var gc = groundCfg ? p.Get<RigGroundingConfigComponent>() : default;
        Report.Check("grounding.config", groundCfg && gc.FootMergeTolerance > 0f && gc.FootBones is { Length: 2 } && gc.RollContacts is { Length: > 0 },
            $"component {groundCfg}, merge {gc.FootMergeTolerance}, feet {gc.FootBones?.Length}, contacts {gc.RollContacts?.Length}");
        bool guardCfg = p.Has<GuardPoseConfigComponent>() && p.Has<GuardPoseStateComponent>();
        var guc = guardCfg ? p.Get<GuardPoseConfigComponent>() : default;
        Report.Check("guard.config", guardCfg && guc.Frequency > 0f && Sys<PoseCache>().Get(guc.Pose) != null,
            $"components {guardCfg}, pose {guc.Pose.Id}, frequency {guc.Frequency}");
        bool ledgeCfg = p.Has<LedgePoseConfigComponent>() && p.Has<LedgePoseStateComponent>();
        var lc = ledgeCfg ? p.Get<LedgePoseConfigComponent>() : default;
        Report.Check("ledge.config", ledgeCfg && lc.HangFrequency > 0f && lc.ShimmyStep > 0f && Sys<PoseCache>().Get(lc.HangPose) != null && Sys<PoseCache>().Get(lc.CrouchPose) != null,
            $"components {ledgeCfg}, hang {lc.HangPose.Id}, crouch {lc.CrouchPose.Id}, shimmy step {lc.ShimmyStep}");
        bool jumpCfg = p.Has<JumpLeanConfigComponent>() && p.Has<JumpLeanStateComponent>();
        var jc = jumpCfg ? p.Get<JumpLeanConfigComponent>() : default;
        Report.Check("jumplean.config", jumpCfg && jc.MaxLean > 0f && jc.Frequency > 0f, $"components {jumpCfg}, max lean {jc.MaxLean}, frequency {jc.Frequency}");
        bool avoidCfg = p.Has<WallAvoidConfigComponent>() && p.Has<WallAvoidStateComponent>();
        var wa = avoidCfg ? p.Get<WallAvoidConfigComponent>() : default;
        Report.Check("wallavoid.config", avoidCfg && wa.BoneClearance > 0f && wa.RayHeights is { Length: > 0 } && wa.UpperBones is { Length: > 0 } && wa.LowerBones is { Length: > 0 },
            $"components {avoidCfg}, clearance {wa.BoneClearance}, rays {wa.RayHeights?.Length}");
        // The climb pose's tuning comes from the entity prototype (ClimbPoseConfig), not from the system.
        bool climbCfg = p.Has<ClimbPoseConfigComponent>() && p.Has<ClimbPoseStateComponent>();
        var cc = climbCfg ? p.Get<ClimbPoseConfigComponent>() : default;
        Report.Check("climb.config", climbCfg && cc.HangWeight > 0f && cc.Step > 0f && Sys<PoseCache>().Get(cc.HangPose) != null,
            $"components {climbCfg}, hang {cc.HangPose} x{cc.HangWeight}, step {cc.Step}");
        Entity head = bones["head"];

        // The player faces +X with the foe 2.3 m in front: squared up to it (the combat stance, inside 2.5 m), out of reach of
        // the fists and past the kick's range (1.15-2 m), so a light press throws the jab, not the kick, and nothing lands.
        var spot = Pos(p);
        float yaw = MathF.PI / 2f;
        var ahead = Vector3.Transform(Vector3.UnitZ, CombatMovementSystem.Orientation(Vector3.UnitY, yaw));
        var foeSpot = spot + ahead * 2.3f;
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
        // The feet standing in the plain guard (Atk_Guard keys no legs): their height above the body's floor.
        float FootHeight(string bone) => Vector3.Dot(SkeletonHierarchy.ComputeWorldMatrix(bones[bone]).GetTranslation().ToFloat() - Pos(p),
            Vector3.Transform(Vector3.UnitY, p.Get<TransformComponent>().Rotation));
        float standL = FootHeight("foot.L"), standR = FootHeight("foot.R");

        // One move thrown at the foe: track the striking hand, the move's head offset and the head against the guard.
        IEnumerator Throw(string name, bool heavy, string side)
        {
            ref var a = ref p.Get<CombatActionComponent>();
            if (heavy) a.Intent.Heavy = true; else a.Intent.Attack = true;
            float maxOffset = 0f, maxUsed = 0f, maxHeadTurn = 0f, bestFist = 180f, bestRest = 0f;
            bool struck = false;
            var states = new System.Text.StringBuilder();
            CombatActionState last = (CombatActionState)255;
            float t = 0f;
            for (; t < 3f; t += ScenarioApp.LastDelta)
            {
                HoldFoe();
                yield return null;
                var state = p.Get<CombatActionComponent>().State;
                if (state != last) { states.Append($"{state}@{t:0.00} "); last = state; }
                float off = attacks.HeadOffsetDegrees(p);
                maxOffset = MathF.Max(maxOffset, off);
                maxUsed = MathF.Max(maxUsed, loco.LastMoveOffset(p));
                maxHeadTurn = MathF.Max(maxHeadTurn, Angle(HeadInBody(p, head), guardHead));
                // The strike: the active window and the follow-through hold at the start of the recovery. The hand should
                // close into the fist by the time the blow is out (it starts from whatever the stance and the crossfade had).
                var act = p.Get<CombatActionComponent>();
                if (state == CombatActionState.Active || (state == CombatActionState.Recovery && act.StateTime < act.StateLength * AttackAnimationSystem.FollowHold))
                {
                    var (offFist, offRest) = Hand(side);
                    bestFist = MathF.Min(bestFist, offFist);
                    bestRest = MathF.Max(bestRest, offRest);
                    struck = true;
                }
                if (struck && state == CombatActionState.Idle) break;
            }
            Report.Info($"{name}: states {states}");
            Report.Info($"{name}: struck {struck}, fist off {bestFist:0.0} deg (rest {bestRest:0.0}, fist vs rest {fistFromRest:0.0}), head offset max {maxOffset:0.0} deg (look used {maxUsed:0.0}), head turned {maxHeadTurn:0.0} deg from the guard, {t:0.00} s");
            Report.Check($"{name}.fist", struck && bestFist < 10f && bestRest > fistFromRest * 0.5f,
                $"fingers {bestFist:0.0} deg off the fist at the strike, {bestRest:0.0} deg off rest (fist is {fistFromRest:0.0} deg off rest)");
            Report.Check($"{name}.head-offset", maxOffset > 2f && maxUsed > 2f, $"move turned the head {maxOffset:0.0} deg, head look kept {maxUsed:0.0} deg");
            Report.Check($"{name}.head-follows-move", maxHeadTurn > MathF.Min(maxOffset * 0.4f, 6f), $"head turned {maxHeadTurn:0.0} deg from the guard (move offset {maxOffset:0.0})");
            // Settle back into the guard: the offset lets go.
            for (float s = 0; s < 1.2f; s += ScenarioApp.LastDelta) { Place(p, spot, yaw); HoldFoe(); yield return null; }
            Report.Check($"{name}.offset-clears", attacks.HeadOffsetDegrees(p) == 0f && loco.LastMoveOffset(p) == 0f,
                $"{attacks.HeadOffsetDegrees(p):0.0} deg left after the move ({p.Get<CombatActionComponent>().State})");
        }

        var jab = Throw("jab", false, "L"); while (jab.MoveNext()) yield return null;

        // ------------------------------------------------------------------ the alternate guard's side-on stance
        // After a jab the fists settle into GuardAlt (Atk_GuardAlt): the hips keyed turned to the right for a narrow
        // silhouette, the feet bladed. Both used to be masked off by the guard layer (upper body only).
        for (float s = 0; s < 0.8f; s += ScenarioApp.LastDelta) { Place(p, spot, yaw); HoldFoe(); yield return null; }
        {
            var act = p.Get<CombatActionComponent>();
            var alt = Sys<PoseCache>().Get("Atk_GuardAlt");
            bool hasHips = alt != null && alt.TryFind("hips", out int hk);
            Quaternion altHips = hasHips && alt!.TryFind("hips", out int k2) ? alt.Samples[k2].Rotation : Quaternion.Identity;
            Quaternion restHips = rest.TryGetValue("hips", out var rh) ? rh.Rotation : Quaternion.Identity;
            Quaternion nowHips = bones.TryGetValue("hips", out var hb) ? hb.Get<TransformComponent>().Rotation : Quaternion.Identity;
            float keyed = Angle(altHips, restHips), off = Angle(nowHips, altHips), turned = Angle(nowHips, restHips);
            float guardW = Sys<GuardAnimationSystem>().GuardWeight(p);
            float stance = loco.LastStanceShift.GetValueOrDefault(p);
            Report.Info($"guard {act.GuardPoseId} (weight {guardW:0.00}, squared up {p.Get<CombatMovementComponent>().SquaredUp}): hips {turned:0.0} deg off rest, {off:0.0} deg off the key (keyed {keyed:0.0} deg), feet moved {stance:0.000} m into the stance");
            Report.Check("guardalt.active", act.GuardPoseId == "Atk_GuardAlt" && guardW > 0.9f && hasHips, $"guard {act.GuardPoseId}, weight {guardW:0.00}");
            Report.Check("guardalt.hips", keyed > 10f && off < keyed * 0.25f, $"hips {off:0.0} deg off the key, {turned:0.0} deg off rest (key turns them {keyed:0.0} deg)");
            Report.Check("guardalt.stance-feet", stance > 0.02f, $"feet moved {stance:0.000} m into the stance");
            // The guard's legs set its height: both feet stand on the floor (the body is lowered into the wide stance)
            // instead of hanging in the air under hips held at standing height.
            float maxL = 0f, maxR = 0f;
            for (float s = 0; s < 0.5f; s += ScenarioApp.LastDelta)
            {
                Place(p, spot, yaw); HoldFoe(); yield return null;
                maxL = MathF.Max(maxL, FootHeight("foot.L") - standL);
                maxR = MathF.Max(maxR, FootHeight("foot.R") - standR);
            }
            float hipsDrop = Sys<GuardAnimationSystem>().GuardHeight(p);
            Report.Info($"guardalt feet above their standing height: L {maxL:0.000} m, R {maxR:0.000} m (standing L {standL:0.000}, R {standR:0.000}); guard lowers the body {hipsDrop:0.000} m");
            Report.Check("guardalt.feet-grounded", maxL < 0.03f && maxR < 0.03f, $"feet L {maxL:0.000} m, R {maxR:0.000} m above standing");
        }
        guardHead = HeadInBody(p, head);
        // After a jab the fists settle into GuardAlt, whose pool is the cross: a light press throws it (right hand).
        var cross = Throw("cross", false, "R"); while (cross.MoveNext()) yield return null;

        // ------------------------------------------------------------------ the combat shuffle
        // The foe (no brain) walks straight at the player while squared up: in the combat stance moving forward is the
        // shuffle too (the side-step stepping), not the forward walk cycle.
        float maxSide = 0f; bool squared = false;
        for (float s = 0; s < 1.0f; s += ScenarioApp.LastDelta)
        {
            Place(p, spot, yaw);
            ref var fm = ref foe.Get<CombatMovementComponent>();
            fm.Intent.Move = new Vector2(0f, 0.5f);
            fm.Intent.Run = false;
            foe.Get<CombatActionComponent>().Intent = default;
            yield return null;
            squared |= foe.Get<CombatMovementComponent>().SquaredUp;
            if (foe.Has<ProceduralLocomotionComponent>())
                maxSide = MathF.Max(maxSide, foe.Get<ProceduralLocomotionComponent>().SideStep);
        }
        foe.Get<CombatMovementComponent>().Intent.Move = Vector2.Zero;
        Report.Info($"foe walking in: squared up {squared}, shuffle weight max {maxSide:0.00}, moved {Vector3.Distance(Pos(foe), foeSpot):0.00} m");
        Report.Check("shuffle.forward", squared && maxSide > 0.8f, $"squared up {squared}, shuffle weight {maxSide:0.00}");
    }
}
